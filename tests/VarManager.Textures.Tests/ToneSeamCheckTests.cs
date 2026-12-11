using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-3: the tone match's inter-tile seam check (SPEC 6.3) on a made-up body: a flat 40 × 40 cm
/// sheet whose left half is the torso tile (surface Hips) and right half the limbs tile (surface
/// Legs), so the seam table has one torso|limbs seam down the middle (x = 0).
/// </summary>
public class ToneSeamCheckTests : IDisposable
{
    private const int Size = 256;
    private const int Cells = 20;
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // ---- The made-up body ----

    private static (float U, float V) TorsoUv(float x, float y) => (0.1f + 0.4f * (x + 20f) / 20f, 0.1f + 0.8f * y / 40f);

    private static (float U, float V) LimbsUv(float x, float y) => (0.1f + 0.4f * x / 20f, 0.1f + 0.8f * y / 40f);

    /// <summary>Writes the sheet's figure and UV set .dsf files. Every surface of the real tile table is listed (the tile maps need them); only Hips and Legs have polygons.</summary>
    internal static (string Figure, string UvSet) WriteBody(string folder)
    {
        Directory.CreateDirectory(folder);
        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        var vertices = new List<(float X, float Y)>();
        var uvs = new List<(float U, float V)>();
        for (var j = 0; j <= Cells; j++)
        {
            for (var i = 0; i <= Cells; i++)
            {
                float x = -20f + 40f * i / Cells, y = 40f * j / Cells;
                vertices.Add((x, y));
                uvs.Add(x <= 0 ? TorsoUv(x, y) : LimbsUv(x, y));
            }
        }
        // The middle column's limbs-side UVs, used by the right half's polygons next to it.
        var seamUv = uvs.Count;
        for (var j = 0; j <= Cells; j++)
            uvs.Add(LimbsUv(0, 40f * j / Cells));
        int V(int i, int j) => j * (Cells + 1) + i;
        var polygons = new List<int[]>();
        var overrides = new List<int[]>();
        for (var j = 0; j < Cells; j++)
        {
            for (var i = 0; i < Cells; i++)
            {
                var polygon = polygons.Count;
                var right = i >= Cells / 2;
                polygons.Add([0, right ? 1 : 0, V(i, j), V(i + 1, j), V(i + 1, j + 1), V(i, j + 1)]);
                if (i == Cells / 2)
                {
                    overrides.Add([polygon, V(i, j), seamUv + j]);
                    overrides.Add([polygon, V(i, j + 1), seamUv + j + 1]);
                }
            }
        }
        var figure = Path.Combine(folder, "Body.dsf");
        var uvSet = Path.Combine(folder, "BodyUv.dsf");
        File.WriteAllText(figure, $$"""
            { "geometry_library": [ { "id": "Body",
              "vertices": { "values": [ {{string.Join(", ", vertices.Select(v => $"[{F(v.X)}, {F(v.Y)}, 0]"))}} ] },
              "polygon_groups": { "values": [ "hip" ] },
              "polygon_material_groups": { "values": [ "Hips", "Legs", "Face", "Lips", "Nostrils", "Ears", "Head", "Neck", "Nipples", "Torso", "Feet", "Fingernails", "Forearms", "Hands", "Shoulders", "Toenails" ] },
              "polylist": { "values": [ {{string.Join(", ", polygons.Select(p => "[" + string.Join(", ", p) + "]"))}} ] } } ] }
            """, Encoding.UTF8);
        File.WriteAllText(uvSet, $$"""
            { "uv_set_library": [ { "id": "BodyUv", "vertex_count": {{vertices.Count}},
              "uvs": { "values": [ {{string.Join(", ", uvs.Select(u => $"[{F(u.U)}, {F(u.V)}]"))}} ] },
              "polygon_vertex_indices": [ {{string.Join(", ", overrides.Select(o => "[" + string.Join(", ", o) + "]"))}} ] } ] }
            """, Encoding.UTF8);
        return (figure, uvSet);
    }

    private sealed class Body
    {
        public required string Figure { get; init; }
        public required string UvSet { get; init; }
        public required UvTileMaps Torso { get; init; }
        public required UvTileMaps Limbs { get; init; }
        public required SeamTable Table { get; init; }
    }

    private Body Build()
    {
        var (figure, uvSet) = WriteBody(_temp.File("daz"));
        var geometry = DsfReader.LoadGeometry(figure);
        var uv = DsfReader.LoadUvSet(uvSet);
        return new Body
        {
            Figure = figure,
            UvSet = uvSet,
            Torso = UvTileMapBuilder.Build(geometry, uv, VamTileTable.Default["torso"], Size),
            Limbs = UvTileMapBuilder.Build(geometry, uv, VamTileTable.Default["limbs"], Size),
            Table = SeamTableBuilder.Build(geometry, uv, VamTileTable.Default, Size),
        };
    }

    private static float Gaussian(Random random) =>
        (float)(Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));

    /// <summary>Procedural skin on the tile's islands (base colour plus noise in L, a and b), black gutter, 8-bit quantized.</summary>
    /// <param name="lPerCm">With a value: L rises by this much per cm of the sheet's x (continuous across the seam at x = 0).</param>
    private static PlanarImage Skin(UvTileMaps maps, int seed, Lab colour, double lSpread = 1.5, double lPerCm = 0)
    {
        var random = new Random(seed);
        var image = new PlanarImage(Size, Size, 3);
        var torso = maps.Tile == "torso";
        for (var i = 0; i < Size * Size; i++)
        {
            if (maps.Island[i] < 0)
                continue;
            var u = (i % Size + 0.5) / Size;
            var x = (u - 0.1) / 0.4 * 20 - (torso ? 20 : 0);
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(colour.L + lPerCm * x + lSpread * Gaussian(random), colour.A + 0.75 * Gaussian(random), colour.B + 0.75 * Gaussian(random)));
            image[0][i] = ImageIO.Quantize8((float)r) / 255f;
            image[1][i] = ImageIO.Quantize8((float)g) / 255f;
            image[2][i] = ImageIO.Quantize8((float)b) / 255f;
        }
        return image;
    }

    /// <summary>The image with every island texel moved by <paramref name="dL"/> in L (8-bit quantized).</summary>
    private static PlanarImage Lighter(PlanarImage source, UvTileMaps maps, double dL)
    {
        var result = source.Clone();
        for (var i = 0; i < source.PixelCount; i++)
        {
            if (maps.Island[i] < 0)
                continue;
            var lab = ColorSpace.SrgbToLab(source[0][i], source[1][i], source[2][i]);
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(lab.L + dL, lab.A, lab.B));
            result[0][i] = ImageIO.Quantize8((float)r) / 255f;
            result[1][i] = ImageIO.Quantize8((float)g) / 255f;
            result[2][i] = ImageIO.Quantize8((float)b) / 255f;
        }
        return result;
    }

    private static ToneSeamCheck Check(Body body, PlanarImage torsoBefore, PlanarImage limbsBefore, PlanarImage torsoAfter, PlanarImage limbsAfter)
    {
        var check = new ToneSeamCheck(body.Table, ["torso", "limbs"], SeamCheck.DefaultDepth(Size));
        check.Add("torso", body.Torso, torsoBefore, torsoAfter);
        check.Add("limbs", body.Limbs, limbsBefore, limbsAfter);
        return check;
    }

    // ---- The check itself ----

    [Fact]
    public void The_made_up_body_has_one_torso_limbs_seam()
    {
        var body = Build();
        var seam = Assert.Single(body.Table.Named("torso|limbs"));
        Assert.True(seam.CrossTile);
        Assert.True(seam.SampleCount > 50, $"{seam.SampleCount} samples");
        Assert.Empty(body.Table.Named("torso|genitals"));
    }

    [Fact]
    public void Control_an_output_with_a_step_at_the_seam_fails_the_check()
    {
        var body = Build();
        var torso = Skin(body.Torso, 1, new Lab(65, 12, 16));
        var limbs = Skin(body.Limbs, 2, new Lab(65, 12, 16));

        // Unchanged: nothing added.
        var same = Check(body, torso, limbs, torso, limbs).Results();
        var seam = same.Single(r => r.Name == "torso|limbs");
        Assert.True(seam.Measured);
        Assert.Equal(0, seam.Added, 9);
        Assert.True(seam.Passed);
        Assert.True(seam.MeanBefore < 1.5, $"two halves of one tone: dE {seam.MeanBefore:0.00} across the seam");

        // The torso side 3 L lighter: a step of about 3 the new set didn't have.
        var worse = Check(body, torso, limbs, Lighter(torso, body.Torso, 3), limbs).Results().Single(r => r.Name == "torso|limbs");
        Assert.True(worse.Added is > 2 and < 4, $"added dE {worse.Added:0.00}");
        Assert.False(worse.Passed);
        Assert.Contains("WORSE", worse.Describe());

        // A step of 0.3 stays within the 0.5 allowed.
        var slight = Check(body, torso, limbs, Lighter(torso, body.Torso, 0.3), limbs).Results().Single(r => r.Name == "torso|limbs");
        Assert.True(slight.Added is > 0 and <= ToneSeamCheck.MaxAdded, $"added dE {slight.Added:0.00}");
        Assert.True(slight.Passed);

        // Both sides moved alike: the seam is no worse.
        var both = Check(body, torso, limbs, Lighter(torso, body.Torso, 5), Lighter(limbs, body.Limbs, 5)).Results().Single(r => r.Name == "torso|limbs");
        Assert.True(Math.Abs(both.Added) < 0.3, $"added dE {both.Added:0.00}");
        Assert.True(both.Passed);
    }

    [Fact]
    public void Control_a_local_step_over_a_quarter_of_the_seam_fails_the_check()
    {
        // The reviewer's case: 2 L lighter on the torso side over a quarter of the seam (the bottom
        // quarter of the island, v 0.1 to 0.3). Its mean over the whole seam stays under 0.5, so a
        // mean-only check would let it through; the 90th percentile of the per-sample increase doesn't.
        var body = Build();
        var torso = Skin(body.Torso, 9, new Lab(65, 12, 16));
        var limbs = Skin(body.Limbs, 10, new Lab(65, 12, 16));
        var lighter = Lighter(torso, body.Torso, 2);
        var local = torso.Clone();
        var firstRow = (int)((1 - 0.3) * Size);
        for (var i = firstRow * Size; i < Size * Size; i++)
        {
            for (var c = 0; c < 3; c++)
                local[c][i] = lighter[c][i];
        }
        var result = Check(body, torso, limbs, local, limbs).Results().Single(r => r.Name == "torso|limbs");
        // The mean alone would pass: the step is diluted over the other three quarters.
        Assert.True(result.Added is > 0 and <= ToneSeamCheck.MaxAdded, $"mean added {result.Added:0.000}");
        Assert.True(result.AddedP90 > ToneSeamCheck.MaxLocalAdded, $"P90 added {result.AddedP90:0.000}");
        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("P90"));
        Assert.Contains("WORSE", result.Describe());

        // The same step over the whole seam fails on the mean as well.
        var whole = Check(body, torso, limbs, lighter, limbs).Results().Single(r => r.Name == "torso|limbs");
        Assert.Contains(whole.Failures, f => f.StartsWith("the mean"));
    }

    [Fact]
    public void An_existing_step_that_shrinks_is_better_not_worse()
    {
        var body = Build();
        var torso = Skin(body.Torso, 3, new Lab(60, 12, 16));
        var limbs = Skin(body.Limbs, 4, new Lab(66, 12, 16));
        var result = Check(body, torso, limbs, Lighter(torso, body.Torso, 4), limbs).Results().Single(r => r.Name == "torso|limbs");
        Assert.True(result.MeanBefore is > 5 and < 7, $"before {result.MeanBefore:0.00}");
        Assert.True(result.Added < -3, $"added {result.Added:0.00}");
        Assert.True(result.Passed);
    }

    [Fact]
    public void Detail_contrast_alone_is_not_a_seam_step()
    {
        // A spread scale of 1.3 on L (the clamp's top) raises the noise on both sides. Per texel that
        // would read as a step about 0.3 × the noise's ΔE; averaged along the seam it stays under the
        // limit. (At 256 px the window is only 7 samples; at 4096 it is 33.)
        var body = Build();
        var torso = Skin(body.Torso, 5, new Lab(65, 12, 16), lSpread: 2);
        var limbs = Skin(body.Limbs, 6, new Lab(65, 12, 16), lSpread: 2);
        PlanarImage Stretch(PlanarImage source, UvTileMaps maps)
        {
            var result = source.Clone();
            for (var i = 0; i < source.PixelCount; i++)
            {
                if (maps.Island[i] < 0)
                    continue;
                var lab = ColorSpace.SrgbToLab(source[0][i], source[1][i], source[2][i]);
                var (r, g, b) = ColorSpace.LabToSrgb(new Lab(65 + 1.3 * (lab.L - 65), lab.A, lab.B));
                result[0][i] = ImageIO.Quantize8((float)r) / 255f;
                result[1][i] = ImageIO.Quantize8((float)g) / 255f;
                result[2][i] = ImageIO.Quantize8((float)b) / 255f;
            }
            return result;
        }
        var result = Check(body, torso, limbs, Stretch(torso, body.Torso), Stretch(limbs, body.Limbs)).Results().Single(r => r.Name == "torso|limbs");
        Assert.True(result.Added < 0.5, $"added {result.Added:0.00} (before {result.MeanBefore:0.00}, after {result.MeanAfter:0.00})");
    }

    [Fact]
    public void Seams_that_cant_be_measured_say_why()
    {
        var body = Build();
        var torso = Skin(body.Torso, 7, new Lab(65, 12, 16));
        var limbs = Skin(body.Limbs, 8, new Lab(65, 12, 16));

        var results = Check(body, torso, limbs, torso, limbs).Results();
        Assert.Contains("job has no genitals tile", results.Single(r => r.Name == "torso|genitals").NotMeasured);

        var withGenitals = new ToneSeamCheck(body.Table, ["torso", "limbs", "genitals"], 1);
        withGenitals.Add("torso", body.Torso, torso, torso);
        withGenitals.Add("limbs", body.Limbs, limbs, limbs);
        var genitals = withGenitals.Results().Single(r => r.Name == "torso|genitals");
        Assert.False(genitals.Measured);
        Assert.True(genitals.Passed);
        Assert.Contains("O7", genitals.NotMeasured);

        var noTable = new ToneSeamCheck(null, ["torso", "limbs"], 1, "no UV set").Results();
        Assert.All(noTable, r => Assert.False(r.Measured));
        Assert.Equal("no UV set", noTable.Single(r => r.Name == "torso|limbs").NotMeasured);

        // A tile missing from the check is a caller error, not a silent pass.
        var half = new ToneSeamCheck(body.Table, ["torso", "limbs"], 1);
        half.Add("torso", body.Torso, torso, torso);
        Assert.Throws<InvalidOperationException>(() => half.Results());
    }

    [Fact]
    public void The_torso_genitals_seam_is_measured_when_the_seam_table_has_it()
    {
        // The genitalia graft of the seam table tests: its quad meets the torso tile.
        var (graft, graftUv) = SeamTableTests.Genitalia();
        var table = SeamTableBuilder.Build(SeamTableTests.Geometry(), SeamTableTests.UvSet(), SeamTableTests.Tiles, 100, graft, graftUv);
        var torsoMaps = UvTileMapBuilder.Build(SeamTableTests.Geometry(), SeamTableTests.UvSet(), SeamTableTests.Tiles["torso"], 100);
        var genitalsMaps = UvTileMapBuilder.Build(graft, graftUv, SeamTableTests.Tiles["genitals"], 100);
        PlanarImage Flat(float v)
        {
            var image = new PlanarImage(100, 100, 3);
            foreach (var plane in image.Planes)
                Array.Fill(plane, v);
            return image;
        }
        var check = new ToneSeamCheck(table, ["torso", "genitals"], 1);
        check.Add("torso", torsoMaps, Flat(0.6f), Flat(0.6f));
        check.Add("genitals", genitalsMaps, Flat(0.6f), Flat(0.7f));
        var result = check.Results().Single(r => r.Name == "torso|genitals");
        Assert.True(result.Measured);
        Assert.Equal(0, result.MeanBefore, 6);
        Assert.True(result.Added > 3, $"added {result.Added:0.00}");
        Assert.False(result.Passed);
        Assert.Contains("job has no limbs tile", check.Results().Single(r => r.Name == "torso|limbs").NotMeasured);
    }

    // ---- The job ----

    private sealed record Run(JobResult Result, JsonNode Report, string Log, PlanarImage[] Outputs);

    private Run RunJob(string name, IReadOnlyList<string> originals, IReadOnlyList<string> news, Body body, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File(name), Inputs = [.. originals, .. news, body.Figure, body.UvSet], Seed = 7 };
        job.Parameters["tiles"] = string.Join(",", ToneTiles(originals.Count));
        foreach (var (key, value) in parameters)
            job.Parameters[key] = value;
        var result = JobRunner.Run(job, _temp.Path);
        var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        var log = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-log_")).Path);
        var outputs = result.Files.Where(f => Path.GetFileName(f.Path).Contains("_tone_")).OrderBy(f => f.Path, StringComparer.Ordinal)
            .Select(f => ImageIO.Load(f.Path).Image).ToArray();
        return new Run(result, report, log, outputs);
    }

    private static string[] ToneTiles(int count) => count == 3 ? ["torso", "limbs", "genitals"] : ["torso", "limbs"];

    private string Save(PlanarImage image, string name)
    {
        var path = _temp.File(Path.Combine("in", name + ".png"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ImageIO.SavePng(image, path);
        return path;
    }

    private static JsonNode Seam(JsonNode report, string name) =>
        report["seamCheck"]!["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == name)!;

    [Fact]
    public void Global_job_passes_the_check_and_prints_it_in_the_job_log()
    {
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 11, new Lab(55, 15, 20)), "o_torsoD"), Save(Skin(body.Limbs, 12, new Lab(56, 15, 20)), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 13, new Lab(68, 10, 14)), "n_torsoD"), Save(Skin(body.Limbs, 14, new Lab(68.5, 10, 14)), "n_limbsD")];
        var run = RunJob("global", originals, news, body);

        var seam = Seam(run.Report, "torso|limbs");
        Assert.True(seam["passed"]!.GetValue<bool>());
        Assert.True(seam["added"]!.GetValue<double>() <= ToneSeamCheck.MaxAdded);
        Assert.False(run.Report["seamCheck"]!["fellBack"]!.GetValue<bool>());
        Assert.Contains("job has no genitals tile", Seam(run.Report, "torso|genitals")["notMeasured"]!.GetValue<string>());
        Assert.Contains("seam check (SPEC 6.3", run.Log);
        Assert.Contains("torso|limbs: new set dE", run.Log);
        Assert.Contains(": ok", run.Log);
        Assert.Contains("torso|genitals: not measured: the job has no genitals tile", run.Log);
        Assert.Contains("mode global: passed", run.Log);
        Assert.Contains("tone-match: asked mode global, written mode global;", run.Log);
        Assert.Equal("global", run.Report["requestedMode"]!.GetValue<string>());
        Assert.True(seam["addedP90"]!.GetValue<double>() <= ToneSeamCheck.MaxLocalAdded);
        Assert.Empty(seam["failures"]!.AsArray());
    }

    [Fact]
    public void Spatial_job_that_carries_the_originals_seam_falls_back_to_global()
    {
        // The original has a clear torso/limbs step (dE 8); the new set has none. The spatial mode
        // carries the original's tone map, seam included (blurred into a ramp by the stitched base): the check fails, the job falls back to the
        // global mode, whose output is the global run's to the byte.
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 21, new Lab(55, 15, 20)), "o_torsoD"), Save(Skin(body.Limbs, 22, new Lab(63, 15, 20)), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 23, new Lab(68, 10, 14)), "n_torsoD"), Save(Skin(body.Limbs, 24, new Lab(68, 10, 14)), "n_limbsD")];
        var spatial = RunJob("spatial", originals, news, body, ("mode", "spatial"));
        var global = RunJob("global", originals, news, body);

        var attempts = spatial.Report["seamCheck"]!["attempts"]!.AsArray();
        Assert.Equal(2, attempts.Count);
        Assert.Equal("spatial", attempts[0]!["mode"]!.GetValue<string>());
        Assert.False(attempts[0]!["passed"]!.GetValue<bool>());
        var failed = attempts[0]!["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "torso|limbs")!;
        // T5-4: the stitched base (the default) blurs across the seam, so of the original's sharp step
        // only a ramp is carried (about 1.4 here), still over the gate; each island on its own carries it whole.
        Assert.True(failed["added"]!.GetValue<double>() > ToneSeamCheck.MaxAdded, $"the spatial output's added dE {failed["added"]}");
        var island = RunJob("island", originals, news, body, ("mode", "spatial"), ("spatialSeams", "island"));
        var islandFailed = island.Report["seamCheck"]!["attempts"]!.AsArray()[0]!["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "torso|limbs")!;
        Assert.True(islandFailed["added"]!.GetValue<double>() > 4, $"the per-island output's added dE {islandFailed["added"]}");
        Assert.True(attempts[1]!["passed"]!.GetValue<bool>());
        Assert.True(spatial.Report["seamCheck"]!["fellBack"]!.GetValue<bool>());
        Assert.Equal("global", spatial.Report["mode"]!.GetValue<string>());
        Assert.Null(spatial.Report["mix"]);
        Assert.True(spatial.Log.Contains("mode spatial: FAILED"), spatial.Log);
        Assert.Contains("WORSE: the mean is worse by", spatial.Log);
        Assert.Contains("tone-match: asked mode spatial, written mode global;", spatial.Log);
        Assert.Equal("spatial", spatial.Report["requestedMode"]!.GetValue<string>());
        Assert.Contains("mode global: passed", spatial.Log);
        Assert.Contains("the output is mode global instead", spatial.Log);

        // The written tiles are the global run's.
        var spatialNames = spatial.Result.Files.Where(f => f.Path.Contains("_tone_")).Select(f => Path.GetFileName(f.Path)).Order();
        var globalNames = global.Result.Files.Where(f => f.Path.Contains("_tone_")).Select(f => Path.GetFileName(f.Path)).Order();
        Assert.Equal(globalNames, spatialNames);
    }

    [Fact]
    public void Stitched_spatial_job_keeps_a_gradient_across_the_seam_that_per_island_steps()
    {
        // T5-4: the original's L rises 0.4 per cm across the whole sheet (continuous over the seam), the
        // new set is flat. Each island blurred on its own makes base(O) − base(N) step at the seam and the
        // check fails; the stitched base (the default) runs on across it and passes as asked.
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 41, new Lab(60, 15, 20), lPerCm: 0.4), "o_torsoD"), Save(Skin(body.Limbs, 42, new Lab(60, 15, 20), lPerCm: 0.4), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 43, new Lab(66, 10, 14)), "n_torsoD"), Save(Skin(body.Limbs, 44, new Lab(66, 10, 14)), "n_limbsD")];
        var island = RunJob("island", originals, news, body, ("mode", "spatial"), ("spatialSigma", 240), ("spatialSeams", "island"), ("seamCheck", "warn"));
        var stitched = RunJob("stitched", originals, news, body, ("mode", "spatial"), ("spatialSigma", 240));
        static JsonNode Seam(Run run) => run.Report["seamCheck"]!["seams"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "torso|limbs")!;
        var before = Seam(island);
        var after = Seam(stitched);
        Assert.False(before["passed"]!.GetValue<bool>(), before.ToJsonString());
        Assert.True(before["added"]!.GetValue<double>() > 1, before.ToJsonString());
        Assert.True(after["passed"]!.GetValue<bool>(), after.ToJsonString());
        Assert.True(after["added"]!.GetValue<double>() < 0.25, after.ToJsonString());
        Assert.Equal("spatial", stitched.Report["mode"]!.GetValue<string>());
        Assert.False(stitched.Report["seamCheck"]!["fellBack"]!.GetValue<bool>());
        Assert.Equal("stitch", stitched.Report["spatialSeams"]!.GetValue<string>());
        Assert.True(stitched.Report["spatialSeamsBuilt"]!.GetValue<bool>());
        Assert.Equal("island", island.Report["spatialSeams"]!.GetValue<string>());
        Assert.Contains("spatialSeams stitch (T5-4)", stitched.Log);

        // A rerun is byte-identical.
        var again = RunJob("again", originals, news, body, ("mode", "spatial"), ("spatialSigma", 240));
        Assert.Equal(stitched.Result.Files.Where(f => f.Path.Contains("_tone_")).Select(f => File.ReadAllBytes(f.Path)),
            again.Result.Files.Where(f => f.Path.Contains("_tone_")).Select(f => File.ReadAllBytes(f.Path)));
    }

    [Fact]
    public void Seam_check_warn_writes_the_spatial_output_with_a_warning()
    {
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 21, new Lab(55, 15, 20)), "o_torsoD"), Save(Skin(body.Limbs, 22, new Lab(63, 15, 20)), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 23, new Lab(68, 10, 14)), "n_torsoD"), Save(Skin(body.Limbs, 24, new Lab(68, 10, 14)), "n_limbsD")];
        var run = RunJob("warn", originals, news, body, ("mode", "spatial"), ("seamCheck", "warn"));

        Assert.Equal("spatial", run.Report["mode"]!.GetValue<string>());
        Assert.False(run.Report["seamCheck"]!["passed"]!.GetValue<bool>());
        Assert.False(run.Report["seamCheck"]!["fellBack"]!.GetValue<bool>());
        Assert.Single(run.Report["seamCheck"]!["attempts"]!.AsArray());
        Assert.Contains("FAILED (written anyway: seamCheck warn)", run.Log);
        Assert.Contains("WARNING (seamCheck warn)", run.Log);
        Assert.Throws<JobException>(() => RunJob("bad", originals, news, body, ("seamCheck", "ignore")));
    }

    [Fact]
    public void A_global_spread_scale_that_widens_a_step_falls_back_to_scales_capped_at_1()
    {
        // The new set has a step of dE 3 and half the original's L spread, so the global transform
        // scales L by 1.3: the step grows to about 3.9. Capped at 1 it stays 3.
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 31, new Lab(60, 15, 20), lSpread: 8), "o_torsoD"), Save(Skin(body.Limbs, 32, new Lab(60, 15, 20), lSpread: 8), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 33, new Lab(64, 10, 14), lSpread: 3), "n_torsoD"), Save(Skin(body.Limbs, 34, new Lab(67, 10, 14), lSpread: 3), "n_limbsD")];
        var run = RunJob("capped", originals, news, body);

        var attempts = run.Report["seamCheck"]!["attempts"]!.AsArray();
        Assert.Equal(2, attempts.Count);
        Assert.False(attempts[0]!["passed"]!.GetValue<bool>());
        Assert.Equal(1.3, attempts[0]!["maxScale"]!.GetValue<double>());
        Assert.Equal(1, attempts[1]!["maxScale"]!.GetValue<double>());
        var seam = Seam(run.Report, "torso|limbs");
        Assert.True(seam["passed"]!.GetValue<bool>());
        Assert.True(seam["added"]!.GetValue<double>() <= ToneSeamCheck.MaxAdded, $"added {seam["added"]}");
        Assert.All(run.Report["transform"]!["matrix"]!.AsArray().Select((v, i) => (v!.GetValue<double>(), i)).Where(x => x.i % 4 == 0),
            x => Assert.True(x.Item1 <= 1 + 1e-9, $"scale {x.Item1}"));
        Assert.Contains("with the spread scales capped at 1: passed", run.Log);
    }

    /// <summary>
    /// T5-5: the capped fallback path with abTransfer separate writes the bytes it wrote before T5-5
    /// (hash recorded on main before the change).
    /// </summary>
    [RecordedBytesFact]
    public void The_capped_fallback_with_separate_writes_the_previous_bytes()
    {
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 31, new Lab(60, 15, 20), lSpread: 8), "o_torsoD"), Save(Skin(body.Limbs, 32, new Lab(60, 15, 20), lSpread: 8), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 33, new Lab(64, 10, 14), lSpread: 3), "n_torsoD"), Save(Skin(body.Limbs, 34, new Lab(67, 10, 14), lSpread: 3), "n_limbsD")];
        var run = RunJob("capped-separate", originals, news, body, ("abTransfer", "separate"));
        Assert.True(run.Report["seamCheck"]!["fellBack"]!.GetValue<bool>());
        Assert.Equal("1e36d1e98d62ec5f,af9d0c9c053944b7", ToneMatchTests.Hashes(run.Result));
    }

    [Fact]
    public void A_genitals_tile_without_uv_data_is_reported_not_measured()
    {
        var body = Build();
        PlanarImage Genitals(Lab colour, int seed)
        {
            // A square of skin on a black background (no UV data: the flat background is found in the image).
            var random = new Random(seed);
            var image = new PlanarImage(Size, Size, 3);
            for (var y = 64; y < 192; y++)
            {
                for (var x = 64; x < 192; x++)
                {
                    var (r, g, b) = ColorSpace.LabToSrgb(new Lab(colour.L + 3 * Gaussian(random), colour.A, colour.B));
                    var i = y * Size + x;
                    image[0][i] = ImageIO.Quantize8((float)r) / 255f;
                    image[1][i] = ImageIO.Quantize8((float)g) / 255f;
                    image[2][i] = ImageIO.Quantize8((float)b) / 255f;
                }
            }
            return image;
        }
        string[] originals = [Save(Skin(body.Torso, 41, new Lab(55, 15, 20)), "o_torsoD"), Save(Skin(body.Limbs, 42, new Lab(56, 15, 20)), "o_limbsD"), Save(Genitals(new Lab(52, 18, 20), 43), "o_genitalsD")];
        string[] news = [Save(Skin(body.Torso, 44, new Lab(68, 10, 14)), "n_torsoD"), Save(Skin(body.Limbs, 45, new Lab(68.5, 10, 14)), "n_limbsD"), Save(Genitals(new Lab(64, 12, 15), 46), "n_genitalsD")];
        var run = RunJob("genitals", originals, news, body);

        Assert.True(Seam(run.Report, "torso|limbs")["passed"]!.GetValue<bool>());
        Assert.Contains("O7", Seam(run.Report, "torso|genitals")["notMeasured"]!.GetValue<string>());
        Assert.Contains("torso|genitals: not measured: the genitals tile has no UV data yet (open check O7)", run.Log);
    }

    [Fact]
    public void Without_a_uv_set_the_seams_are_not_measured()
    {
        var body = Build();
        string[] originals = [Save(Skin(body.Torso, 51, new Lab(55, 15, 20)), "o_torsoD"), Save(Skin(body.Limbs, 52, new Lab(56, 15, 20)), "o_limbsD")];
        string[] news = [Save(Skin(body.Torso, 53, new Lab(68, 10, 14)), "n_torsoD"), Save(Skin(body.Limbs, 54, new Lab(68.5, 10, 14)), "n_limbsD")];
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File("nouv"), Inputs = [.. originals, .. news], Seed = 7 };
        job.Parameters["tiles"] = "torso,limbs";
        job.Parameters["withoutUvSet"] = true;
        var result = JobRunner.Run(job, _temp.Path);
        var log = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-log_")).Path);
        Assert.Contains("torso|limbs: not measured: no UV set", log);
    }
}
