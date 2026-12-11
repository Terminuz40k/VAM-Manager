using System.Text.Json;
using VarManager.Core.Shared;
using VarManager.Textures.Daz;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>
/// The optional genitals graft investigation (T11-8e): the graft fields of the plugin's mesh dump
/// (Shared <see cref="MeshDump"/>), the lenient reader, and the comparison of the graft mesh's UV
/// islands with the template's graft islands, on the procedural layout of <see cref="GenitalLayout"/>
/// and a synthetic graft mesh drawn on the same grid (no DAZ or VaM data).
/// </summary>
public class GraftCompareTests
{
    private const int N = GenitalLayout.N;

    /// <summary>
    /// A graft dump whose quads are the template's grid cells: InnerA, InnerB, the ring without its
    /// hole, and the hip patch, all of material defaultmat; plus one quad of another material away
    /// from everything. The ring's outer border vertices are welded to "body" vertices.
    /// </summary>
    internal static MeshDumpData SyntheticGraft(float shiftPixels = 0, bool withHip = true)
    {
        var uvs = new List<float>();
        var polygons = new List<int[]>();
        var materials = new List<int>();
        var welds = new List<int>();
        void Grid((int X0, int Y0, int X1, int Y1) r, bool ring, int material)
        {
            int cols = (r.X1 - r.X0) / 8, rows = (r.Y1 - r.Y0) / 8, start = uvs.Count / 2;
            for (var j = 0; j <= rows; j++)
            {
                for (var i = 0; i <= cols; i++)
                {
                    int x = r.X0 + 8 * i, y = r.Y0 + 8 * j;
                    uvs.Add((x + 0.5f + shiftPixels) / N);
                    uvs.Add(1f - (y + 0.5f) / N);
                    if (ring && (i == 0 || j == 0 || i == cols || j == rows))
                        welds.AddRange([start + j * (cols + 1) + i, 1000 + welds.Count / 2]);
                }
            }
            var hole = GenitalLayout.Hole;
            for (var j = 0; j < rows; j++)
            {
                for (var i = 0; i < cols; i++)
                {
                    int x = r.X0 + 8 * i, y = r.Y0 + 8 * j;
                    if (ring && x >= hole.X0 && x < hole.X1 && y >= hole.Y0 && y < hole.Y1)
                        continue;
                    int a = start + j * (cols + 1) + i;
                    polygons.Add([a, a + 1, a + cols + 2, a + cols + 1]);
                    materials.Add(material);
                }
            }
        }
        Grid(GenitalLayout.InnerA, false, 0);
        Grid(GenitalLayout.InnerB, false, 0);
        Grid(GenitalLayout.Ring, true, 0);
        if (withHip)
            Grid(GenitalLayout.Hip, false, 0);
        Grid((400, 400, 480, 480), false, 1); // not defaultmat: never drawn

        var count = uvs.Count / 2;
        var positions = new float[3 * count];
        for (var i = 0; i < count; i++)
        {
            positions[3 * i] = uvs[2 * i];
            positions[3 * i + 1] = uvs[2 * i + 1];
        }
        var bases = new int[count];
        for (var i = 0; i < count; i++)
            bases[i] = i;
        return new MeshDumpData
        {
            Atom = "Person",
            Character = "Synthetic",
            UvSet = "Synthetic UV",
            Mesh = "graftMesh",
            DumpedAt = "2026-12-11T12:00:00+01:00",
            BaseVertexCount = count,
            Positions = positions,
            Uvs = uvs.ToArray(),
            UvBaseVertex = bases,
            MaterialNames = ["defaultmat", "other"],
            Polygons = polygons.ToArray(),
            PolygonMaterial = materials.ToArray(),
            Welds = welds.ToArray(),
            HiddenPolygons = [5, 6, 7],
            GraftToBaseVertexCount = 2000,
        };
    }

    private static MeshDumpFile Read(MeshDumpData data) => MeshDumpFile.Parse(MeshDump.ToJson(data), "meshdump-graft-Synthetic_UV.json");

    // ---- the format ----

    [Fact]
    public void Graft_fields_round_trip_and_older_dumps_still_read()
    {
        var data = SyntheticGraft();
        var dump = Read(data);
        Assert.Equal(data.Polygons.Length, dump.Polygons.Length);
        Assert.Equal(data.Polygons[3], dump.Polygons[3]);
        Assert.Equal(data.PolygonMaterial, dump.PolygonMaterial);
        Assert.Equal(["defaultmat", "other"], dump.MaterialNames);
        Assert.Equal(data.Welds, dump.Welds);
        Assert.Equal([5, 6, 7], dump.HiddenPolygons);
        Assert.Equal(2000, dump.GraftToBaseVertexCount);

        // A T2-5 dump (no graft fields) reads as before, with the graft fields empty.
        var plain = SyntheticGraft();
        plain.MaterialNames = null;
        plain.Polygons = null;
        plain.PolygonMaterial = null;
        plain.Welds = null;
        plain.HiddenPolygons = null;
        plain.GraftToBaseVertexCount = 0;
        var json = MeshDump.ToJson(plain);
        Assert.DoesNotContain("polygons", json);
        Assert.DoesNotContain("welds", json);
        var old = MeshDumpFile.Parse(json, "meshdump-old.json");
        Assert.Empty(old.Polygons);
        Assert.Empty(old.Welds);
        Assert.Equal(data.Uvs.Length / 2, old.UvVertexCount);
    }

    [Fact]
    public void A_polygon_outside_the_UV_vertices_or_unpaired_welds_are_refused()
    {
        var data = SyntheticGraft();
        data.Polygons[0] = [0, 1, data.Uvs.Length / 2];
        Assert.Contains("polygon 0 uses UV vertex", Assert.Throws<InvalidDataException>(() => Read(data)).Message);

        data = SyntheticGraft();
        data.Welds = [1, 2, 3];
        Assert.Contains("pairs", Assert.Throws<InvalidDataException>(() => Read(data)).Message);

        data = SyntheticGraft();
        data.PolygonMaterial = [0];
        Assert.Contains("polygonMaterial", Assert.Throws<InvalidDataException>(() => Read(data)).Message);
    }

    [Fact]
    public void The_survey_is_valid_json_listing_every_mesh()
    {
        var json = MeshDump.SurveyToJson("Person", "Some \"name\"", "UV set", "2026-12-11T12:00:00+01:00",
        [
            new MeshSurveyEntry { Path = "body", Type = "DAZMergedMesh", Role = "dazMesh", BaseVertexCount = 3, MaterialNames = ["a", "b"] },
            new MeshSurveyEntry { Path = "graft", Type = "DAZMesh", Role = "graftMesh", WeldCount = 4, GraftTo = "body" },
        ]);
        using var document = JsonDocument.Parse(json);
        var meshes = document.RootElement.GetProperty("meshes");
        Assert.Equal(2, meshes.GetArrayLength());
        Assert.Equal("graftMesh", meshes[1].GetProperty("role").GetString());
        Assert.Equal(4, meshes[1].GetProperty("weldCount").GetInt32());
        Assert.Equal("Some \"name\"", document.RootElement.GetProperty("character").GetString());
        using var empty = JsonDocument.Parse(MeshDump.SurveyToJson("Person", null, null, null, []));
        Assert.Equal(0, empty.RootElement.GetProperty("meshes").GetArrayLength());
        Assert.EndsWith(".json", MeshDump.SurveyPathFor("UV: Base Female"));
        Assert.Contains("meshdump-survey-UV__Base_Female", MeshDump.SurveyPathFor("UV: Base Female"));
    }

    // ---- the comparison ----

    [Fact]
    public void A_graft_drawn_on_the_template_grid_matches_it()
    {
        var result = GraftMeshComparison.Compare(Read(SyntheticGraft()), GenitalLayout.Template());
        var report = result.Describe();
        Assert.True(result.MaterialFound);
        Assert.Equal(SyntheticGraft().PolygonMaterial.Count(m => m == 0), result.PolygonsDrawn);
        Assert.Equal(4, result.TemplateIslands.Count);
        Assert.Equal(4, result.MeshIslands.Count);
        Assert.All(result.TemplateIslands, i => Assert.True(i.Covered > 0.99, report));
        Assert.True(result.Iou > 0.95, report);
        Assert.Equal(0, result.MeshOnlyFar + result.TemplateOnlyFar);
        Assert.Equal(result.WeldUvs.Count, result.WeldsOnTemplate);
        Assert.True(result.WeldUvs.Count > 0);
        Assert.Contains(GraftMeshComparison.MatchLine, report);
        Assert.Contains("of material defaultmat", report);
        Assert.Contains("hidden body polygons: 3", report);
    }

    [Fact]
    public void A_shifted_or_missing_island_is_different()
    {
        var shifted = GraftMeshComparison.Compare(Read(SyntheticGraft(shiftPixels: 16)), GenitalLayout.Template());
        Assert.False(shifted.Matches);
        Assert.True(shifted.MeshOnlyFar > 0 && shifted.TemplateOnlyFar > 0);
        Assert.Contains(GraftMeshComparison.DifferentLine, shifted.Describe());

        var noHip = GraftMeshComparison.Compare(Read(SyntheticGraft(withHip: false)), GenitalLayout.Template());
        Assert.False(noHip.Matches);
        Assert.Equal(3, noHip.MeshIslands.Count);
        Assert.Contains(noHip.TemplateIslands, i => i.Covered < 0.01);

        // A generous tolerance accepts the shift.
        var lenient = GraftMeshComparison.Compare(Read(SyntheticGraft(shiftPixels: 16)), GenitalLayout.Template(),
            new GraftCompareOptions { Tolerance = 16 * 4096.0 / N + 8 });
        Assert.True(lenient.Matches, lenient.Describe());
    }

    [Fact]
    public void Without_the_material_every_polygon_is_drawn_and_without_polygons_it_refuses()
    {
        var data = SyntheticGraft();
        data.MaterialNames = ["skin", "other"];
        var result = GraftMeshComparison.Compare(Read(data), GenitalLayout.Template());
        Assert.False(result.MaterialFound);
        Assert.Equal(data.Polygons.Length, result.PolygonsDrawn);
        Assert.Equal(5, result.MeshIslands.Count);
        Assert.Contains("no material named defaultmat", result.Describe());

        data.Polygons = null;
        data.PolygonMaterial = null;
        Assert.Contains("no polygons", Assert.Throws<InvalidDataException>(() => GraftMeshComparison.Compare(Read(data), GenitalLayout.Template())).Message);
        Assert.Throws<ArgumentException>(() => GraftMeshComparison.Compare(Read(SyntheticGraft()), new PlanarImage(8, 4, 3)));
        Assert.Throws<ArgumentException>(() => GraftMeshComparison.Compare(Read(SyntheticGraft()), GenitalLayout.Template(), new GraftCompareOptions { Tolerance = -1 }));
    }

    [Fact]
    public void Polygons_in_another_UV_tile_are_moved_into_it()
    {
        var data = SyntheticGraft();
        for (var i = 0; i < data.Uvs.Length; i += 2)
            data.Uvs[i] += 1f; // UDIM tile 1002
        var result = GraftMeshComparison.Compare(Read(data), GenitalLayout.Template());
        Assert.Equal(result.PolygonsDrawn, result.PolygonsShifted);
        Assert.True(result.Matches, result.Describe());
        Assert.Contains("moved into 0..1", result.Describe());
    }

    // ---- the job and the sheet ----

    [Fact]
    public void Job_is_registered_writes_the_report_and_sheet_and_is_repeatable()
    {
        Assert.Contains(GraftCompareJob.TypeName, JobRegistry.CreateDefault().Types);
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("in"));
        var dumpPath = dir.File(Path.Combine("in", "meshdump-graft-Synthetic_UV.json"));
        File.WriteAllText(dumpPath, MeshDump.ToJson(SyntheticGraft()));
        var templatePath = dir.File(Path.Combine("in", "template.png"));
        ImageIO.SavePng(GenitalLayout.Template(), templatePath);

        var job = new JobFile { Type = GraftCompareJob.TypeName, Inputs = [dumpPath, templatePath], Output = dir.File("out") };
        var first = JobRunner.Run(job, dir.Path);
        var report = Assert.Single(first.Files, f => f.Path.EndsWith(".txt", StringComparison.Ordinal));
        Assert.StartsWith("graft-compare_", Path.GetFileName(report.Path));
        Assert.Contains(GraftMeshComparison.MatchLine, File.ReadAllText(report.Path));
        var sheet = Assert.Single(first.Files, f => f.Path.EndsWith(".png", StringComparison.Ordinal));
        Assert.StartsWith("graft-compare-sheet_", Path.GetFileName(sheet.Path));
        Assert.All(JobRunner.Run(job, dir.Path).Files, f => Assert.False(f.Written));

        job.Parameters["sheet"] = false;
        Assert.DoesNotContain(JobRunner.Run(job, dir.Path).Files, f => f.Path.EndsWith(".png", StringComparison.Ordinal));
        job.Parameters["maxDifference"] = 2;
        Assert.Contains("maxDifference", Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path)).Message);
        job.Parameters.Remove("maxDifference");
        job.Inputs = [templatePath, templatePath]; // a PNG where the dump goes
        Assert.Contains(GraftCompareJob.TypeName, Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path)).Message);
        job.Inputs = [dumpPath];
        Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path));
    }
}

/// <summary>vmtex mesh graft-compare through Main.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class GraftCompareCliTests
{
    [Fact]
    public void Graft_compare_prints_the_report_and_exits_3_when_they_differ()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("in"));
        var good = dir.File(Path.Combine("in", "meshdump-graft-good.json"));
        File.WriteAllText(good, MeshDump.ToJson(GraftCompareTests.SyntheticGraft()));
        var bad = dir.File(Path.Combine("in", "meshdump-graft-bad.json"));
        File.WriteAllText(bad, MeshDump.ToJson(GraftCompareTests.SyntheticGraft(shiftPixels: 16)));
        var template = dir.File(Path.Combine("in", "template.png"));
        ImageIO.SavePng(GenitalLayout.Template(), template);

        var console = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            Assert.Equal(0, Cli.Program.Main(["mesh", "graft-compare", good, "--template", template, "--out", dir.File("out"), "--param", "sheet=false"]));
            Assert.Contains(GraftMeshComparison.MatchLine, captured.ToString());
            Assert.Equal(Cli.Program.ExitFlagged, Cli.Program.Main(["mesh", "graft-compare", bad, "--template", template, "--out", dir.File("out"),
                "--param", "sheet=false", "--save", dir.File("graft-job.json")]));
            Assert.True(File.Exists(dir.File("graft-job.json")));
            Assert.Equal(Cli.Program.ExitError, Cli.Program.Main(["mesh", "graft-compare", good, "--out", dir.File("out")]));
            Assert.Equal(Cli.Program.ExitRefused, Cli.Program.Main(["mesh", "graft-compare", good, "--template", template, "--out", dir.File("in")]));
        }
        finally
        {
            Console.SetOut(console);
        }
    }
}
