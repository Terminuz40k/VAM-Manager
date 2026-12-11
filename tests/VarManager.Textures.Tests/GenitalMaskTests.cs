using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8a on a procedural layout: a 512 px wire-line template with two inner islands, a ring with a
/// mesh hole (the vulva opening) and an anus patch below it, and a hip patch; a smooth torso map and
/// a genitals map that is the torso with the inner islands, the opening area and a stray spot on the
/// hip patch repainted.
/// </summary>
public class GenitalMaskTests : IDisposable
{
    internal const int N = 512;
    private const int Cell = 8;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // Layout, in pixels of the 512 template. Each island is a grid of 8 px cells on its rectangle.
    internal static readonly (int X0, int Y0, int X1, int Y1) InnerA = (200, 40, 312, 104);
    internal static readonly (int X0, int Y0, int X1, int Y1) InnerB = (216, 128, 296, 200);
    internal static readonly (int X0, int Y0, int X1, int Y1) Ring = (160, 240, 352, 456);
    internal static readonly (int X0, int Y0, int X1, int Y1) Hole = (232, 296, 280, 360);
    internal static readonly (int X0, int Y0, int X1, int Y1) Hip = (16, 320, 96, 384);
    internal static readonly (int X, int Y, int R) Anus = (256, 420, 12);
    internal static readonly (int X, int Y, int R) HipSpot = (56, 352, 10);

    /// <summary>White with 1 px dark grid lines over each island; the hole's inner lines are left out, so it's one large cell.</summary>
    internal static PlanarImage Template()
    {
        var image = new PlanarImage(N, N, 3);
        foreach (var plane in image.Planes)
            Array.Fill(plane, 1f);
        void Line(int x, int y)
        {
            for (var c = 0; c < 3; c++)
                image[c][y * N + x] = 0.3f;
        }
        foreach (var (x0, y0, x1, y1) in new[] { InnerA, InnerB, Ring, Hip })
        {
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var onGrid = (x - x0) % Cell == 0 || (y - y0) % Cell == 0;
                    var inHole = x > Hole.X0 && x < Hole.X1 && y > Hole.Y0 && y < Hole.Y1;
                    if (onGrid && !((x0, y0) == (Ring.X0, Ring.Y0) && inHole))
                        Line(x, y);
                }
            }
        }
        return image;
    }

    internal static PlanarImage Torso()
    {
        var image = new PlanarImage(N, N, 3);
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                image[0][i] = 0.80f + 0.05f * x / N;
                image[1][i] = 0.62f + 0.04f * y / N;
                image[2][i] = 0.52f;
            }
        }
        return image;
    }

    /// <summary>The torso, with the inner islands pink, the ring painted within 8 px of the hole and on the anus, and a stray spot on the hip patch.</summary>
    internal static PlanarImage Genitals()
    {
        var image = Torso();
        void Paint(int i, float r, float g, float b)
        {
            image[0][i] = r;
            image[1][i] = g;
            image[2][i] = b;
        }
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                if (Inside(InnerA, x, y) || Inside(InnerB, x, y))
                    Paint(i, 0.85f, 0.45f, 0.55f);
                else if (Inside(Ring, x, y) && x >= Hole.X0 - 8 && x <= Hole.X1 + 8 && y >= Hole.Y0 - 8 && y <= Hole.Y1 + 8)
                    Paint(i, 0.75f, 0.45f, 0.45f);
                else if (Square(x - Anus.X) + Square(y - Anus.Y) <= Anus.R * Anus.R)
                    Paint(i, 0.45f, 0.35f, 0.35f);
                else if (Square(x - HipSpot.X) + Square(y - HipSpot.Y) <= HipSpot.R * HipSpot.R)
                    Paint(i, 0.6f, 0.4f, 0.3f);
            }
        }
        return image;
    }

    private static int Square(int v) => v * v;

    internal static bool Inside((int X0, int Y0, int X1, int Y1) box, int x, int y) => x >= box.X0 && x <= box.X1 && y >= box.Y0 && y <= box.Y1;

    private static float At(float[] plane, int x, int y) => plane[y * N + x];

    private static GenitalMaskSet Build() => GenitalMaskBuilder.Build(Template(), Torso(), Genitals());

    [Fact]
    public void Finds_the_islands_the_hole_and_the_two_inner_islands()
    {
        var masks = Build();

        Assert.Equal(4, masks.Islands.Count);
        Assert.Equal(2, masks.InnerIslandCount);
        Assert.Equal(1, masks.Holes);
        Assert.All(masks.Islands.Where(i => i.Inner), i => Assert.True(i.Y1 < Ring.Y0));

        // Island interiors are graft; outside and the hole's middle aren't.
        Assert.Equal(1f, At(masks.Graft, 250, 60));
        Assert.Equal(1f, At(masks.Inner, 250, 60));
        Assert.Equal(1f, At(masks.Inner, 250, 160));
        Assert.Equal(1f, At(masks.Ring, 180, 260));
        Assert.Equal(1f, At(masks.Ring, 40, 340));
        Assert.Equal(0f, At(masks.Graft, 120, 20));
        Assert.Equal(0f, At(masks.Graft, 256, 328));
        Assert.Equal(0f, At(masks.Inner, 180, 260));
    }

    [Fact]
    public void Opening_zone_covers_the_changes_and_the_inner_border_and_nothing_else()
    {
        var masks = Build();
        var torso = ColorSpace.SrgbToLab(Torso());
        var genitals = ColorSpace.SrgbToLab(Genitals());

        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                if (masks.Ring[i] < 1f)
                    continue;
                var changed = ColorSpace.DeltaE76(new Lab(torso[0][i], torso[1][i], torso[2][i]), new Lab(genitals[0][i], genitals[1][i], genitals[2][i])) > 6;
                var nearHole = x >= Hole.X0 - 3 && x <= Hole.X1 + 3 && y >= Hole.Y0 - 3 && y <= Hole.Y1 + 3;
                if ((changed && !Inside(Hip, x, y)) || nearHole)
                    Assert.True(masks.Opening[i] >= 1f, $"({x},{y}) should be fully in the opening zone");
            }
        }

        // Nothing on the inner islands or the hip patch, nothing far from the opening and the anus.
        Assert.All(Enumerable.Range(0, N * N).Where(i => masks.Inner[i] > 0), i => Assert.Equal(0f, masks.Opening[i]));
        Assert.Equal(0f, At(masks.Opening, HipSpot.X, HipSpot.Y));
        Assert.Equal(0f, At(masks.Opening, 176, 256));
        Assert.Equal(0f, At(masks.Opening, 340, 300));

        // The outer edge is feathered.
        Assert.Contains(masks.Opening, v => v is > 0f and < 1f);
    }

    [Fact]
    public void A_template_without_a_hole_still_gives_a_zone_from_the_changes()
    {
        var template = Template();
        // Draw the hole's grid lines too: it becomes ordinary faces.
        for (var y = Hole.Y0; y <= Hole.Y1; y++)
        {
            for (var x = Hole.X0; x <= Hole.X1; x++)
            {
                if ((x - Ring.X0) % Cell == 0 || (y - Ring.Y0) % Cell == 0)
                {
                    for (var c = 0; c < 3; c++)
                        template[c][y * N + x] = 0.3f;
                }
            }
        }
        var masks = GenitalMaskBuilder.Build(template, Torso(), Genitals());

        Assert.Equal(0, masks.Holes);
        Assert.Equal(2, masks.InnerIslandCount);
        Assert.Equal(1f, At(masks.Opening, Anus.X, Anus.Y));
        Assert.Equal(1f, At(masks.Graft, 256, 328));
    }

    [Fact]
    public void Resampling_averages_whole_factors()
    {
        var masks = Build();
        var half = masks.Resample(N / 2);

        Assert.Equal(N / 2, half.Resolution);
        var expected = (At(masks.Opening, 100, 100) + At(masks.Opening, 101, 100) + At(masks.Opening, 100, 101) + At(masks.Opening, 101, 101)) / 4;
        Assert.Equal(expected, half.Opening[50 * (N / 2) + 50], 6);
        Assert.Equal(1f, half.Inner[30 * (N / 2) + 125]);
        Assert.Same(masks, masks.Resample(N));
    }

    [Fact]
    public void The_cache_gives_exactly_what_building_gives()
    {
        var sources = Sources();
        var cache = new GenitalMaskCache(_temp.File("cache"));

        Assert.False(cache.Contains(sources, N));
        var built = cache.GetOrBuild(sources, N);
        Assert.True(cache.Contains(sources, N));
        var hit = cache.GetOrBuild(sources, N);
        var fresh = Build();

        Assert.Equal(fresh.Opening, built.Opening);
        Assert.Equal(built.Opening, hit.Opening);
        Assert.Equal(built.Graft, hit.Graft);
        Assert.Equal(built.Islands, hit.Islands);
        Assert.Equal(fresh.Resample(256).Opening, cache.GetOrBuild(sources, 256).Opening);
        Assert.False(cache.Contains(sources, N, GenitalMaskOptions.Default with { OpeningDilate = 30 }));
    }

    [Fact]
    public void A_damaged_cache_file_is_rebuilt_and_a_changed_map_is_a_miss()
    {
        var (template, torso, genitals) = WriteInputs(_temp.File("in"));
        var sources = GenitalMaskSources.FromFiles(template, torso, genitals);
        var cache = new GenitalMaskCache(_temp.File("cache"));
        var fresh = Build();
        cache.GetOrBuild(sources, N);

        // Damage the cached file: it is a miss, and the next call rebuilds the same masks.
        var file = Assert.Single(Directory.GetFiles(cache.Folder, "genital-masks-*.bin"));
        var bytes = File.ReadAllBytes(file);
        bytes[^10] ^= 0xFF;
        File.WriteAllBytes(file, bytes);
        Assert.False(cache.Contains(sources, N));
        Assert.Equal(fresh.Opening, cache.GetOrBuild(sources, N).Opening);
        Assert.True(cache.Contains(sources, N));

        // Another torsoD (same name, other bytes) is another key.
        var other = Torso();
        other[2][0] = 0.1f;
        ImageIO.SavePng(other, torso);
        Assert.False(cache.Contains(GenitalMaskSources.FromFiles(template, torso, genitals), N));
    }

    private GenitalMaskSources Sources()
    {
        var (template, torso, genitals) = WriteInputs(_temp.File("in"));
        return GenitalMaskSources.FromFiles(template, torso, genitals);
    }

    internal static (string Template, string Torso, string Genitals) WriteInputs(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "template"));
        var template = Path.Combine(folder, "template", "G2F GENS (defaultmat).png");
        ImageIO.SavePng(Template(), template);
        var femaleBase = Path.Combine(folder, "FemaleBase");
        Directory.CreateDirectory(femaleBase);
        var torso = Path.Combine(femaleBase, FemaleBaseMaps.TorsoDiffuse);
        var genitals = Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse);
        // PNG bytes under the .jpg name: WPF's decoder sniffs the format.
        ImageIO.SavePng(Torso(), torso);
        ImageIO.SavePng(Genitals(), genitals);
        return (template, torso, genitals);
    }

    [Fact]
    public void Job_runs_twice_to_the_same_bytes_from_files_or_the_FemaleBase_folder()
    {
        var (template, torso, genitals) = WriteInputs(_temp.File("in"));
        var byFiles = new JobFile { Type = GenitalMasksJob.TypeName, Inputs = [template, torso, genitals], Output = _temp.File("a") };
        var first = JobRunner.Run(byFiles, _temp.Path);
        var again = JobRunner.Run(byFiles, _temp.Path);
        Assert.Equal(first.Files.Select(f => f.Path), again.Files.Select(f => f.Path));
        Assert.All(again.Files, f => Assert.False(f.Written));
        Assert.Equal(7, first.Files.Count); // four masks, report, sheet, job copy

        // The FemaleBase folder as a relative parameter, with a cache: the same masks.
        var byFolder = new JobFile
        {
            Type = GenitalMasksJob.TypeName,
            Inputs = ["in/template/G2F GENS (defaultmat).png"],
            Output = "b",
            Parameters = new JsonObject { ["femaleBase"] = "in/FemaleBase", ["cache"] = "cache", ["sheet"] = false },
        };
        var second = JobRunner.Run(byFolder, _temp.Path);
        foreach (var name in new[] { "genitals_graft_", "genitals_inner_", "genitals_ring_", "genitals_opening_" })
        {
            var a = Path.GetFileName(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith(name, StringComparison.Ordinal)).Path);
            var b = Path.GetFileName(second.Files.Single(f => Path.GetFileName(f.Path).StartsWith(name, StringComparison.Ordinal)).Path);
            Assert.Equal(a, b);
        }
        Assert.NotEmpty(Directory.GetFiles(_temp.File("cache")));

        var report = File.ReadAllText(first.Files.Single(f => f.Path.EndsWith(".txt", StringComparison.Ordinal)).Path);
        Assert.Contains("(2 inner, 2 ring)", report);
        Assert.DoesNotContain("warning", report);
    }

    [Fact]
    public void Job_resamples_to_the_resolution_asked_for()
    {
        var (template, torso, genitals) = WriteInputs(_temp.File("in"));
        var job = new JobFile
        {
            Type = GenitalMasksJob.TypeName,
            Inputs = [template, torso, genitals],
            Output = _temp.File("out"),
            Parameters = new JsonObject { ["resolution"] = 128, ["sheet"] = false },
        };
        var result = JobRunner.Run(job, _temp.Path);
        var opening = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("genitals_opening_", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(128, opening.Width);
    }

    [Fact]
    public void Job_refuses_bad_inputs_and_folders()
    {
        var (template, torso, genitals) = WriteInputs(_temp.File("in"));
        var femaleBase = Path.GetDirectoryName(torso)!;

        JobFile Job(List<string> inputs, JsonObject parameters, string output) =>
            new() { Type = GenitalMasksJob.TypeName, Inputs = inputs, Output = output, Parameters = parameters };

        Assert.Throws<JobException>(() => JobRunner.Run(Job([template, torso], [], _temp.File("o1")), _temp.Path));
        Assert.Throws<JobException>(() => JobRunner.Run(Job([template], [], _temp.File("o2")), _temp.Path));
        Assert.Throws<JobException>(() => JobRunner.Run(Job([template, torso, genitals], new JsonObject { ["dilate"] = 3 }, _temp.File("o3")), _temp.Path));
        Assert.Throws<JobException>(() => JobRunner.Run(Job([template, torso, genitals], new JsonObject { ["innerDeltaE"] = -1 }, _temp.File("o4")), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job([template], new JsonObject { ["femaleBase"] = femaleBase }, Path.Combine(femaleBase, "out")), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job([template, torso, genitals], new JsonObject { ["cache"] = Path.Combine(femaleBase, "cache") }, _temp.File("o5")), _temp.Path));
        Assert.False(Directory.Exists(Path.Combine(femaleBase, "out")));
        Assert.False(Directory.Exists(Path.Combine(femaleBase, "cache")));
    }
}
