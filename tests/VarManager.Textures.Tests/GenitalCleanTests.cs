using System.Text.Json.Nodes;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T7-8: the clean job on the genitals tile, on the procedural T11-8 layout at 1024: hair painted over
/// the mons across the torso border, on the labia and below the opening, a mole beside the opening,
/// and all four maps. Procedural only; no samples and no VaM needed.
/// </summary>
public class GenitalCleanTests(GenitalCleanTests.Scene f, ITestOutputHelper output) : IClassFixture<GenitalCleanTests.Scene>
{
    private const int N = 1024;
    private const int K = N / GenitalLayout.N;

    private static readonly string[] MapNames = ["diffuse", "normal", "specular", "gloss"];

    /// <summary>A mole on the ring's outer side.</summary>
    private static readonly (int X, int Y, int R) Mole = (360, 640, 5);

    public sealed class Scene : IDisposable
    {
        public Scene()
        {
            var femaleBase = Directory.CreateDirectory(Temp.File("FemaleBase")).FullName;
            FemaleBase = femaleBase;
            ImageIO.SavePng(GenitalLayout.Torso(), Path.Combine(femaleBase, FemaleBaseMaps.TorsoDiffuse));
            ImageIO.SavePng(GenitalLayout.Genitals(), Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse));
            Template = Path.Combine(Directory.CreateDirectory(Temp.File("daz")).FullName, "template.png");
            ImageIO.SavePng(GenitalLayout.Template(), Template);
            Layout = new GenitalCleanLayout(GenitalMaskBuilder.Build(GenitalLayout.Template(), GenitalLayout.Torso(), GenitalLayout.Genitals()).Resample(N));

            // One body for both maps, so hair runs across the border without a step.
            var body = BlemishDetectionTests.Skin(N);
            Clean = body.Clone();
            var slopes = new PlanarImage(N, N, 2);
            Hair = new float[N * N];
            float top = GenitalLayout.Ring.Y0 * K;
            foreach (var (x, y, rx, ry, count) in new[] { (512f, top + 2, 110f, 62f, 420), (512f, 660f, 60f, 90f, 160), (512f, 820f, 60f, 40f, 120) })
            {
                var coverage = HairPainter.Paint(body, new HairPainter.Patch(x, y, rx, ry, count, 0.8f, HairPainter.Dark, 0.8f, (8, 18)), seed: 50 + (int)y, slopes, 0.3f);
                for (var i = 0; i < Hair.Length; i++)
                    Hair[i] = Math.Max(Hair[i], coverage[i]);
            }
            var torso = body.Clone();
            var genitals = BlemishDetectionRealFileTests.Paint(body, [new BlemishDetectionRealFileTests.Painted(Mole.X, Mole.Y, Mole.R, 14f, 4f)]);
            var spec = new PlanarImage(N, N, 1);
            var gloss = new PlanarImage(N, N, 1);
            var lum = PatchMatchTests.Luminance(genitals);
            for (var i = 0; i < N * N; i++)
            {
                spec[0][i] = Math.Clamp(0.1f + 0.3f * lum[i] - 0.15f * Hair[i], 0f, 1f);
                gloss[0][i] = Math.Clamp(0.2f + 0.3f * lum[i] - 0.25f * Hair[i], 0f, 1f);
            }
            var folder = Directory.CreateDirectory(Temp.File("textures")).FullName;
            string Save(string name, PlanarImage image)
            {
                var path = Path.Combine(folder, name);
                ImageIO.SavePng(image, path);
                return path;
            }
            Maps = new Dictionary<string, string>
            {
                ["diffuse"] = Save("genitalsD.png", genitals),
                ["normal"] = Save("genitalsN.png", NormalSlopes.Encode(slopes)),
                ["specular"] = Save("genitalsS.png", spec),
                ["gloss"] = Save("genitalsG.png", gloss),
            };
            TorsoPath = Save("torsoD.png", torso);
            CleanGenitals = Save("cleanG.png", Clean);
            CleanTorso = Save("cleanT.png", Clean);
        }

        internal TempDir Temp { get; } = new();
        public string Template { get; }
        public string FemaleBase { get; }
        public GenitalCleanLayout Layout { get; }
        public PlanarImage Clean { get; }
        public float[] Hair { get; }
        public Dictionary<string, string> Maps { get; }
        public string TorsoPath { get; }
        public string CleanGenitals { get; }
        public string CleanTorso { get; }

        public string Mask(string name, float[] plane)
        {
            var path = Temp.File(Path.Combine("textures", name + ".png"));
            ImageIO.SavePng(PlanarImage.FromPlanes(N, N, plane), path);
            return path;
        }

        public JobFile Job(string folder, IEnumerable<(string Role, string Path)> images, params (string Name, JsonNode? Value)[] parameters)
        {
            var list = images.ToList();
            var job = new JobFile { Type = CleanJob.TypeName, Output = Temp.File(folder), Inputs = [Template, .. list.Select(i => i.Path)], Seed = 7 };
            job.Parameters["tile"] = "genitals";
            job.Parameters["femaleBase"] = FemaleBase;
            job.Parameters["roles"] = string.Join(",", list.Select(i => i.Role));
            job.Parameters["sensitivity"] = 0.3;
            foreach (var (name, value) in parameters)
                job.Parameters[name] = value;
            return job;
        }

        public IEnumerable<(string, string)> All => [.. MapNames.Select(m => (m, Maps[m])), (CleanJob.TorsoRole, TorsoPath)];

        public void Dispose() => Temp.Dispose();
    }

    private static string Output(JobResult result, string prefix) =>
        result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;

    private static PlanarImage Load(string path) => ImageIO.Load(path).Image;

    private static bool Same(PlanarImage a, PlanarImage b, int i)
    {
        for (var c = 0; c < a.Channels; c++)
        {
            if (ImageIO.Quantize8(a[c][i]) != ImageIO.Quantize8(b[c][i]))
                return false;
        }
        return true;
    }

    private static JsonNode Json(string path) => JsonNode.Parse(File.ReadAllText(path))!;

    [Fact]
    public void Layout_splits_the_ring_into_search_labia_and_anus_and_keeps_the_hip_patch_out_of_the_hair_search()
    {
        var layout = f.Layout;
        int At(int x, int y) => y * K * N + x * K;
        Assert.Equal(GenitalCleanLayout.RegionNames.Order(StringComparer.Ordinal), GenitalCleanLayout.RegionNames);
        Assert.Equal(1f, layout.Region("genital_mucosa")[At(256, 70)]);
        Assert.Equal(1f, layout.Region("vulva")[At(GenitalLayout.Hole.X0 - 3, 330)]);
        Assert.Equal(1f, layout.Region("vulva")[At(256, GenitalLayout.Hole.Y0 - 6)]);
        Assert.Equal(1f, layout.Region("anus")[At(GenitalLayout.Anus.X, GenitalLayout.Anus.Y)]);
        Assert.Equal(1f, layout.Region("pubic_search")[At(256, 250)]);
        Assert.Equal(1f, layout.Region("pubic_search")[At(180, 330)]);
        Assert.Equal(0f, layout.Region("pubic_search")[At(GenitalLayout.HipSpot.X, GenitalLayout.HipSpot.Y)]);
        Assert.Equal(1f, layout.Island[At(GenitalLayout.HipSpot.X, GenitalLayout.HipSpot.Y)]);
        Assert.True(layout.Opening[At(256, 330)]);
        // Every mesh texel of the fan is in exactly one region, and no region leaves the mesh.
        var union = new int[N * N];
        foreach (var name in GenitalCleanLayout.RegionNames)
        {
            var region = layout.Region(name);
            for (var i = 0; i < union.Length; i++)
                union[i] += region[i] > 0 ? 1 : 0;
        }
        for (var i = 0; i < union.Length; i++)
            Assert.True(union[i] <= (layout.Island[i] > 0 ? 1 : 0));
        Assert.Throws<KeyNotFoundException>(() => layout.Region("areola"));
    }

    [Fact]
    public void Cleans_hair_and_a_mole_on_every_map_together_and_leaves_labia_mucosa_and_anus_bit_identical()
    {
        var result = JobRunner.Run(f.Job("clean", f.All), f.Temp.Path);
        var before = MapNames.Select(m => Load(f.Maps[m])).ToArray();
        var after = MapNames.Select(m => Load(Output(result, $"genitals{char.ToUpperInvariant(m[0])}_clean_"))).ToArray();
        var edit = Load(Output(result, "genitals_clean_edit_"))[0];
        var list = Json(Output(result, "genitals_clean_candidates_"))["candidates"]!.AsArray();
        output.WriteLine(string.Join(Environment.NewLine, list.Select(c => c!.ToJsonString())));
        Assert.Single(list, c => c!["task"]!.GetValue<string>() == "hair");
        // The mole, and at most the stubs of hair cut off at the kept labia.
        var spots = list.Where(c => c!["task"]!.GetValue<string>() == "blemish").Select(c => (X: c!["x"]!.GetValue<double>(), Y: c["y"]!.GetValue<double>())).ToList();
        Assert.Contains(spots, s => Math.Abs(s.X - Mole.X) <= 2 && Math.Abs(s.Y - Mole.Y) <= 2);
        Assert.All(spots, s => Assert.True(s.X is > 440 and < 585 || Math.Abs(s.X - Mole.X) <= 2, $"a spot on bare skin at {s.X},{s.Y}"));

        // Kept zones: the same bytes on every map, though there is hair on them.
        var kept = f.Layout.Union(GenitalCleanLayout.DefaultKeep);
        var hairOnKept = 0;
        for (var i = 0; i < N * N; i++)
        {
            if (edit[i] <= 0.5f || kept[i] > 0)
            {
                for (var m = 0; m < before.Length; m++)
                    Assert.True(Same(before[m], after[m], i), $"{MapNames[m]}: {i % N},{i / N} changed outside the edit or in a kept zone");
            }
            hairOnKept += kept[i] > 0 && f.Hair[i] > 0.5f ? 1 : 0;
        }
        Assert.True(hairOnKept > 500);

        // The hair in the search zone is gone, from the normal map too, and from the gloss and specular.
        var search = f.Layout.Region("pubic_search");
        var texels = Enumerable.Range(0, N * N).Where(i => search[i] > 0 && f.Hair[i] > 0.6f).ToList();
        Assert.True(texels.Count > 500);
        double Mean(PlanarImage image, Func<PlanarImage, int, double> of) => texels.Average(i => of(image, i));
        double Dark(PlanarImage d) => texels.Average(i => Lum(f.Clean, i) - Lum(d, i));
        double Relief(PlanarImage n) => Mean(n, (image, i) => Math.Abs(image[0][i] - 0.5) + Math.Abs(image[1][i] - 0.5));
        output.WriteLine($"hair darker than the skin: {Dark(before[0]):0.000} -> {Dark(after[0]):0.000}; relief {Relief(before[1]):0.000} -> {Relief(after[1]):0.000}");
        Assert.True(Dark(after[0]) < 0.15 * Dark(before[0]));
        Assert.True(Relief(after[1]) < 0.35 * Relief(before[1]));
        foreach (var m in new[] { 2, 3 })
            Assert.True(Mean(after[m], (x, i) => x[0][i]) > Mean(before[m], (x, i) => x[0][i]) + 0.05);
        var mole = Mole.Y * N + Mole.X;
        Assert.True(Lum(after[0], mole) > Lum(before[0], mole) + 0.05);

        // Same job, same bytes.
        var again = JobRunner.Run(f.Job("clean2", f.All), f.Temp.Path);
        foreach (var file in result.Files.Where(x => !Path.GetFileName(x.Path).StartsWith("job_", StringComparison.Ordinal)))
            Assert.Equal(File.ReadAllBytes(file.Path), File.ReadAllBytes(again.Files.Single(x => Path.GetFileName(x.Path) == Path.GetFileName(file.Path)).Path));
    }

    [Fact]
    public void Hair_across_the_border_is_one_region_and_cleaning_adds_no_step()
    {
        var alone = JobRunner.Run(f.Job("alone", [("diffuse", f.Maps["diffuse"])], ("detectOnly", true)), f.Temp.Path);
        var joined = JobRunner.Run(f.Job("joined", [("diffuse", f.Maps["diffuse"]), ("torso", f.TorsoPath)]), f.Temp.Path);
        JsonNode Hair(JobResult r) => Json(Output(r, "genitals_clean_candidates_"))["candidates"]!.AsArray().Single(c => c!["task"]!.GetValue<string>() == "hair")!;
        output.WriteLine(Hair(alone).ToJsonString());
        output.WriteLine(Hair(joined).ToJsonString());
        Assert.True(Hair(joined)["areaPx"]!.GetValue<double>() >= Hair(alone)["areaPx"]!.GetValue<double>());

        // Hair painted over the border, both sides cleaned the same way: the border is measured against the clean torso.
        var border = GenitalBorder.Build(f.Layout, f.Clean);
        Assert.True(border.Stretches > 20);
        Assert.All(border.Links(0, 1), l => Assert.Equal((0, 1), (l.TileA, l.TileB)));
        var skin = border.Steps(f.Clean, f.Clean);
        var after = border.Steps(Load(Output(joined, "genitalsD_clean_")), f.Clean);
        var before = border.Steps(Load(f.Maps["diffuse"]), f.Clean);
        output.WriteLine($"step (dE76) with hair {before.Average():0.00}/{before.Max():0.00}, cleaned {after.Average():0.00}/{after.Max():0.00}, bare skin {skin.Average():0.00}/{skin.Max():0.00}");
        Assert.True(after.Max() < skin.Max() + 1.5, $"{after.Max():0.00} against {skin.Max():0.00}");
        var node = Json(Output(joined, "genitals_clean-report_"))["border"]!;
        Assert.True(node["stretches"]!.GetValue<int>() > 20);
        Assert.NotNull(node["meanBefore"]);
        Assert.NotNull(node["maxAdded"]);
    }

    [Fact]
    public void Painting_over_a_kept_zone_cleans_it_and_protect_still_wins()
    {
        // The hair brush over the labia on the left; protect over part of it.
        float[] Box(int x0, int y0, int x1, int y1)
        {
            var plane = new float[N * N];
            for (var y = y0; y < y1; y++)
                Array.Fill(plane, 1f, y * N + x0, x1 - x0);
            return plane;
        }
        var hair = f.Mask("paintHair", Box(440, 600, 464, 700));
        var protect = f.Mask("paintProtect", Box(440, 600, 464, 630));
        var result = JobRunner.Run(f.Job("painted", [("diffuse", f.Maps["diffuse"]), ("normal", f.Maps["normal"]), ("hair", hair), ("protect", protect)]), f.Temp.Path);
        var before = Load(f.Maps["diffuse"]);
        var after = Load(Output(result, "genitalsD_clean_"));
        var vulva = f.Layout.Region("vulva");
        int changed = 0, guarded = 0;
        for (var y = 600; y < 700; y++)
        {
            for (var x = 440; x < 464; x++)
            {
                var i = y * N + x;
                if (vulva[i] == 0 || Same(before, after, i))
                    continue;
                changed++;
                guarded += y < 630 ? 1 : 0;
            }
        }
        Assert.True(changed > 300, $"{changed} texels of the painted labia changed");
        Assert.Equal(0, guarded);
    }

    [Fact]
    public void A_hairless_map_reports_nothing_and_there_is_nothing_to_clean()
    {
        (string, string)[] maps = [("diffuse", f.CleanGenitals), ("torso", f.CleanTorso)];
        var found = JobRunner.Run(f.Job("bare", maps, ("detectOnly", true)), f.Temp.Path);
        Assert.Empty(Json(Output(found, "genitals_clean_candidates_"))["candidates"]!.AsArray());
        Assert.DoesNotContain(found.Files, x => Path.GetFileName(x.Path).StartsWith("cleanG_clean", StringComparison.Ordinal));
        var none = Assert.Throws<JobException>(() => JobRunner.Run(f.Job("bare2", maps), f.Temp.Path));
        Assert.Contains("nothing to clean", none.Message);
    }

    [Fact]
    public void Refuses_a_torso_on_other_tiles_an_unknown_region_and_a_folder_without_VaMs_maps()
    {
        (string, string)[] maps = [("diffuse", f.Maps["diffuse"])];
        string Why(JobFile job) => Assert.Throws<JobException>(() => JobRunner.Run(job, f.Temp.Path)).Message;

        Assert.Contains(FemaleBaseMaps.TorsoDiffuse, Why(f.Job("e1", maps, ("femaleBase", Directory.CreateDirectory(f.Temp.File("empty")).FullName))));
        Assert.Contains("areola", Why(f.Job("e2", maps, ("hairKeep", "areola"))));
        var (figure, uvSet) = SyntheticBody.Write(f.Temp.File("body"));
        var torso = f.Job("e3", [("diffuse", f.Maps["diffuse"]), ("torso", f.TorsoPath)], ("tile", "torso"));
        torso.Inputs = [figure, uvSet, f.Maps["diffuse"], f.TorsoPath];
        torso.Parameters.Remove("femaleBase");
        Assert.Contains("genitals tile", Why(torso));
        Assert.Contains("femaleBase", Why(f.Job("e4", [("diffuse", f.Maps["diffuse"]), ("diffuse", f.Maps["diffuse"])], ("tile", "torso"), ("roles", "diffuse"))));
        // Nothing is ever written into VaM's folder.
        var inside = f.Job("e5", maps);
        inside.Output = Path.Combine(f.FemaleBase, "out");
        Assert.ThrowsAny<JobException>(() => JobRunner.Run(inside, f.Temp.Path));
        Assert.Equal(2, Directory.GetFileSystemEntries(f.FemaleBase).Length);
    }

    [Fact]
    public void Vmtex_clean_takes_the_genitals_tile_without_DAZ_files()
    {
        var saved = f.Temp.File("genitals-job.json");
        Assert.Equal(0, Cli.Program.Main(["clean", f.Template, f.Maps["diffuse"], "--tile", "genitals", "--female-base", f.FemaleBase,
            "--roles", "diffuse", "--out", f.Temp.File("cli"), "--detect-only", "--save", saved]));
        Assert.Equal(f.FemaleBase, JobFile.Load(saved).Parameters["femaleBase"]!.GetValue<string>());
        Assert.Contains(Directory.EnumerateFiles(f.Temp.File("cli")), x => Path.GetFileName(x).StartsWith("genitals_clean_overlay_", StringComparison.Ordinal));
    }

    private static double Lum(PlanarImage image, int i) => 0.2126 * image[0][i] + 0.7152 * image[1][i] + 0.0722 * image[2][i];
}
