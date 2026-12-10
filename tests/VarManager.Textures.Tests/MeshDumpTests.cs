using System.Text;
using VarManager.Core.Shared;
using VarManager.Textures.Daz;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The optional plugin mesh dump (T2-5): the plugin-side writer (Shared <see cref="MeshDump"/>),
/// the lenient desktop reader and the comparison with a .dsf figure and UV set, on the synthetic
/// body (no DAZ files).
/// </summary>
public class MeshDumpTests
{
    /// <summary>
    /// A dump the way VaM holds the mesh: positions in metres with x mirrored, and every corner UV
    /// that differs from its vertex's own UV as an extra UV vertex after the base vertices.
    /// </summary>
    internal static MeshDumpData VamStyleDump(DsfGeometry figure, DsfUvSet uvSet, bool flipV = false)
    {
        var positions = new float[figure.Positions.Length];
        for (var v = 0; v < figure.VertexCount; v++)
        {
            positions[3 * v] = -figure.Positions[3 * v] / 100f;
            positions[3 * v + 1] = figure.Positions[3 * v + 1] / 100f;
            positions[3 * v + 2] = figure.Positions[3 * v + 2] / 100f;
        }
        var uvs = new List<float>();
        void AddUv(int uv)
        {
            uvs.Add(uvSet.U(uv));
            uvs.Add(flipV ? 1 - uvSet.V(uv) : uvSet.V(uv));
        }
        for (var v = 0; v < figure.VertexCount; v++)
            AddUv(v);
        var corners = uvSet.CornerUvIndices(figure);
        var from = new List<int>();
        var to = new List<int>();
        var seen = new HashSet<(int, int)>();
        for (var c = 0; c < corners.Length; c++)
        {
            var vertex = figure.CornerVertices[c];
            if (corners[c] == vertex || !seen.Add((vertex, corners[c])))
                continue;
            from.Add(vertex);
            to.Add(uvs.Count / 2);
            AddUv(corners[c]);
        }
        return new MeshDumpData
        {
            Atom = "Person",
            Character = "Synthetic",
            UvSet = "Synthetic UV",
            Mesh = "targetMesh",
            DumpedAt = "2026-12-10T12:00:00+01:00",
            BaseVertexCount = figure.VertexCount,
            Positions = positions,
            Uvs = [.. uvs],
            UvBaseVertex = MeshDump.UvBaseVertices(figure.VertexCount, uvs.Count / 2, [.. from], [.. to], null),
        };
    }

    private static (DsfGeometry Figure, DsfUvSet UvSet) SeamBody()
    {
        var (figure, uv) = SyntheticBody.Json(midlineSeam: true);
        return (DsfReader.LoadGeometry(new MemoryStream(Encoding.UTF8.GetBytes(figure)), "SyntheticBody.dsf"),
            DsfReader.LoadUvSet(new MemoryStream(Encoding.UTF8.GetBytes(uv)), "SyntheticUv.dsf"));
    }

    private static MeshDumpFile RoundTrip(MeshDumpData data) => MeshDumpFile.Parse(MeshDump.ToJson(data), "meshdump-test.json");

    [Fact]
    public void Writer_and_reader_round_trip_exactly()
    {
        var (figure, uvSet) = SeamBody();
        var data = VamStyleDump(figure, uvSet);
        var dump = RoundTrip(data);

        Assert.Equal(MeshDump.SchemaVersion, dump.SchemaVersion);
        Assert.Equal("Synthetic", dump.Character);
        Assert.Equal("Synthetic UV", dump.UvSet);
        Assert.Equal("targetMesh", dump.Mesh);
        Assert.Equal(data.Positions, dump.Positions);
        Assert.Equal(data.Uvs, dump.Uvs);
        Assert.Equal(data.UvBaseVertex, dump.UvBaseVertex);
        Assert.True(dump.UvVertexCount > dump.BaseVertexCount, "the midline seam adds UV vertices");
    }

    [Fact]
    public void A_matching_dump_reports_tiny_differences_and_MATCH()
    {
        var (figure, uvSet) = SeamBody();
        var result = MeshDumpComparison.Compare(RoundTrip(VamStyleDump(figure, uvSet)), figure, uvSet);

        Assert.InRange(result.MaxPositionDifference, 0, 1e-4);
        Assert.InRange(result.MaxUvDifference, 0, 1e-6);
        Assert.InRange(result.MaxUvMissing, 0, 1e-6);
        Assert.Contains("times 100", result.PositionMapping);
        Assert.Contains("x mirrored", result.PositionMapping);
        Assert.DoesNotContain("y mirrored", result.PositionMapping);
        Assert.False(result.UvFlipped);
        var report = result.Describe();
        Assert.Contains("Max position difference:", report);
        Assert.Contains("Max UV difference:", report);
        Assert.Contains("RESULT: MATCH", report);
        Assert.True(result.Matches(MeshDumpComparison.DefaultMaxPositionCm, MeshDumpComparison.DefaultMaxUv));
    }

    [Fact]
    public void A_flipped_v_is_found_and_said()
    {
        var (figure, uvSet) = SeamBody();
        var result = MeshDumpComparison.Compare(RoundTrip(VamStyleDump(figure, uvSet, flipV: true)), figure, uvSet);
        Assert.True(result.UvFlipped);
        Assert.InRange(result.MaxUvBothWays, 0, 1e-6);
        Assert.Contains("v flipped", result.Describe());
    }

    [Fact]
    public void A_moved_UV_and_a_moved_vertex_are_reported_with_their_size()
    {
        var (figure, uvSet) = SeamBody();
        var data = VamStyleDump(figure, uvSet);
        data.Uvs[2 * 40] += 0.01f;
        data.Positions[3 * 100 + 1] += 0.005f; // 0.5 cm in metres
        var result = MeshDumpComparison.Compare(RoundTrip(data), figure, uvSet);

        Assert.Equal(0.01, result.MaxUvDifference, 4);
        Assert.Equal(40, result.WorstUvVertex);
        Assert.Equal(0.5, result.MaxPositionDifference, 3);
        Assert.Equal(100, result.WorstVertex);
        Assert.False(result.Matches(MeshDumpComparison.DefaultMaxPositionCm, MeshDumpComparison.DefaultMaxUv));
        Assert.Contains(MeshDumpComparison.DifferentLine, result.Describe());
        // Generous limits let it pass.
        Assert.Contains("RESULT: MATCH", result.Describe(1, 0.1));
    }

    [Fact]
    public void A_seam_VaM_lacks_shows_in_the_dsf_to_dump_difference()
    {
        var (figure, uvSet) = SeamBody();
        var data = VamStyleDump(figure, uvSet);
        // Drop the seam's extra UV vertices: VaM would have one UV where the .dsf has two.
        data.Uvs = data.Uvs[..(2 * figure.VertexCount)];
        data.UvBaseVertex = data.UvBaseVertex[..figure.VertexCount];
        var result = MeshDumpComparison.Compare(RoundTrip(data), figure, uvSet);

        // As is, every VaM UV is in the .dsf set, but the .dsf's second UV at the seam has no match.
        // (The orientation is picked by the worse direction, so neither one hides the gap.)
        Assert.True(result.MaxUvBothWays > 0.1, $"missing seam UV gives {result.MaxUvBothWays}");
        Assert.Contains(MeshDumpComparison.DifferentLine, result.Describe());
    }

    [Fact]
    public void A_different_mesh_is_refused_and_a_longer_one_compared_with_a_note()
    {
        var (figure, uvSet) = SeamBody();
        var data = VamStyleDump(figure, uvSet);

        var shorter = new MeshDumpData { BaseVertexCount = 3, Positions = new float[9], Uvs = new float[6], UvBaseVertex = [0, 1, 2] };
        Assert.Contains("not the same mesh", Assert.Throws<InvalidDataException>(() => MeshDumpComparison.Compare(RoundTrip(shorter), figure, uvSet)).Message);

        // A graft after the figure: extra base vertices, and UV vertices that point at them.
        data.Positions = [.. data.Positions, 0, 0, 0];
        data.BaseVertexCount++;
        data.Uvs = [.. data.Uvs, 0.5f, 0.5f];
        data.UvBaseVertex = [.. data.UvBaseVertex, figure.VertexCount];
        var result = MeshDumpComparison.Compare(RoundTrip(data), figure, uvSet);
        Assert.Contains("compared the first", Assert.Single(result.Notes));
        Assert.Contains("RESULT: MATCH", result.Describe());
    }

    [Fact]
    public void Reader_is_lenient_with_what_the_plugin_or_SimpleJSON_might_write()
    {
        const string json = "\uFEFF{ // written by hand\n \"schemaVersion\": \"1\", \"character\": \"X\",\n"
            + " \"positions\": [\"0.01\", 0, 0, 0, 0.01, 0,],\n \"uvs\": [0.1, 0.2, 0.3, 0.4, 0.5, 0.6],\n}";
        var dump = MeshDumpFile.Parse(json, "hand.json");
        Assert.Equal(2, dump.BaseVertexCount);
        Assert.Equal(3, dump.UvVertexCount);
        Assert.Equal(0.01f, dump.Positions[0]);
        // No uvBaseVertex: the first UV vertices are the base vertices, the rest unknown.
        Assert.Equal([0, 1, -1], dump.UvBaseVertex);
    }

    [Theory]
    [InlineData("not json", "not a readable mesh dump")]
    [InlineData("[1, 2]", "not a mesh dump")]
    [InlineData("{ \"positions\": [0, 0, 0], \"uvs\": [] }", "no schemaVersion")]
    [InlineData("{ \"schemaVersion\": 99, \"positions\": [0, 0, 0], \"uvs\": [] }", "Update Var Manager")]
    [InlineData("{ \"schemaVersion\": 1, \"positions\": [0, 0], \"uvs\": [] }", "x, y, z")]
    [InlineData("{ \"schemaVersion\": 1, \"positions\": [0, 0, \"a\"], \"uvs\": [] }", "not a number")]
    [InlineData("{ \"schemaVersion\": 1, \"positions\": [0, 0, 0] }", "no \"uvs\"")]
    [InlineData("{ \"schemaVersion\": 1, \"baseVertexCount\": 2, \"positions\": [0, 0, 0], \"uvs\": [] }", "cut short")]
    [InlineData("{ \"schemaVersion\": 1, \"positions\": [0, 0, 0], \"uvs\": [0.1, 0.2, 0.3] }", "u, v for every UV vertex")]
    [InlineData("{ \"schemaVersion\": 1, \"uvVertexCount\": 3, \"positions\": [0, 0, 0], \"uvs\": [0.1, 0.2] }", "uvVertexCount says 3")]
    public void Reader_names_the_file_and_the_problem(string json, string expected)
    {
        var e = Assert.Throws<InvalidDataException>(() => MeshDumpFile.Parse(json, "meshdump-bad.json"));
        Assert.Contains("meshdump-bad.json", e.Message);
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void UvBaseVertices_uses_the_seam_map_then_the_dictionary()
    {
        var bases = MeshDump.UvBaseVertices(3, 6, [1, 2, 0], [3, 9, 1], new Dictionary<int, int> { { 4, 0 }, { 3, 2 } });
        // 3 from the seam map (the dictionary doesn't override it), 4 from the dictionary,
        // 5 unknown; the map's 9 is out of range and 1 is a base vertex, both ignored.
        Assert.Equal([0, 1, 2, 1, 0, -1], bases);
    }

    [Theory]
    [InlineData("Base Female", "Saves/PluginData/VarManager/meshdump-Base_Female.json")]
    [InlineData("", "Saves/PluginData/VarManager/meshdump-unknown.json")]
    [InlineData("Olympia/UV:1", "Saves/PluginData/VarManager/meshdump-Olympia_UV_1.json")]
    public void PathFor_is_in_the_bridge_folder_with_a_safe_name(string uvSet, string expected) =>
        Assert.Equal(expected, MeshDump.PathFor(uvSet));

    [Fact]
    public void Writer_escapes_names()
    {
        var json = MeshDump.ToJson(new MeshDumpData
        {
            Character = "A \"quoted\" \\ name \u00E9",
            BaseVertexCount = 1,
            Positions = [1, 2, 3],
            Uvs = [0.5f, 0.25f],
            UvBaseVertex = [0],
        });
        Assert.All(json, c => Assert.True(c < 0x80, "ASCII only"));
        Assert.Equal("A \"quoted\" \\ name \u00E9", MeshDumpFile.Parse(json, "x.json").Character);
    }

    [Fact]
    public void Writer_escapes_control_characters()
    {
        const string name = "line one\nline two\ttab\u0001";
        var json = MeshDump.ToJson(new MeshDumpData { Character = name, BaseVertexCount = 1, Positions = [1, 2, 3], Uvs = [], UvBaseVertex = [] });
        Assert.Contains("\\u000a", json);
        Assert.Contains("\\u0009", json);
        Assert.Contains("\\u0001", json);
        Assert.All(json.Split("\"character\"")[1].Split('\n')[0], c => Assert.True(c >= ' ', "no raw control character in the name"));
        Assert.Equal(name, MeshDumpFile.Parse(json, "x.json").Character);
    }

    [Fact]
    public void Unmapped_UV_vertices_give_DIFFERENT_with_their_count()
    {
        var (figure, uvSet) = SeamBody();
        var data = VamStyleDump(figure, uvSet);
        var last = data.UvBaseVertex.Length - 1;
        data.UvBaseVertex[last] = -1;
        data.UvBaseVertex[last - 1] = -1;
        var result = MeshDumpComparison.Compare(RoundTrip(data), figure, uvSet);

        Assert.Equal(2, result.UnmappedUvVertices);
        Assert.False(result.Matches(1, 1));
        var report = result.Describe(1, 1); // generous limits: only the unmapped vertices fail it
        Assert.Contains(MeshDumpComparison.DifferentLine, report);
        Assert.Contains("2 UV vertices in the dump have no base vertex", report);
    }

    [Fact]
    public void A_dump_without_UVs_gives_DIFFERENT()
    {
        var (figure, uvSet) = SeamBody();
        var data = VamStyleDump(figure, uvSet);
        data.Uvs = [];
        data.UvBaseVertex = [];
        var result = MeshDumpComparison.Compare(RoundTrip(data), figure, uvSet);

        Assert.Equal(0, result.ComparedUvVertices);
        Assert.True(double.IsPositiveInfinity(result.MaxUvMissing));
        Assert.False(result.Matches(1, 1));
        var report = result.Describe(1, 1);
        Assert.Contains(MeshDumpComparison.DifferentLine, report);
        Assert.Contains("a vertex has no UV in the dump", report);
    }

    [Fact]
    public void A_difference_exactly_at_the_limit_still_matches()
    {
        var (figure, uvSet) = SeamBody();
        var result = MeshDumpComparison.Compare(RoundTrip(VamStyleDump(figure, uvSet)), figure, uvSet);
        var (position, uv) = (result.MaxPositionDifference, result.MaxUvBothWays);
        Assert.True(position > 0, "metres to cm leaves a tiny rounding difference to test with");

        Assert.True(result.Matches(position, uv));
        Assert.Contains("RESULT: MATCH", result.Describe(position, uv));
        Assert.False(result.Matches(position * 0.5, uv));
    }

    [Fact]
    public void The_report_says_what_the_check_compares()
    {
        var (figure, uvSet) = SeamBody();
        var report = MeshDumpComparison.Compare(RoundTrip(VamStyleDump(figure, uvSet, flipV: true)), figure, uvSet).Describe();
        Assert.Contains("compares the UVs at each vertex, not which face uses which UV", report);
        Assert.Contains("still count as a match", report);
        Assert.Contains("v flipped", report);
        Assert.Contains("x mirrored", report);
    }

    // ---- the job ----

    [Fact]
    public void Job_is_registered_writes_the_report_and_is_repeatable()
    {
        Assert.Contains(MeshCompareJob.TypeName, JobRegistry.CreateDefault().Types);
        using var dir = new TempDir();
        var (figurePath, uvPath) = SyntheticBody.Write(dir.File("daz"), midlineSeam: true);
        var (figure, uvSet) = (DsfReader.LoadGeometry(figurePath), DsfReader.LoadUvSet(uvPath));
        Directory.CreateDirectory(dir.File("vam"));
        var dumpPath = dir.File(Path.Combine("vam", "meshdump-Synthetic_UV.json"));
        File.WriteAllText(dumpPath, MeshDump.ToJson(VamStyleDump(figure, uvSet)));

        var job = new JobFile { Type = MeshCompareJob.TypeName, Inputs = [dumpPath, figurePath, uvPath], Output = dir.File("out") };
        var first = JobRunner.Run(job, dir.Path);
        var report = Assert.Single(first.Files, f => f.Path.EndsWith(".txt", StringComparison.Ordinal));
        Assert.StartsWith("mesh-compare_", Path.GetFileName(report.Path));
        Assert.Contains("RESULT: MATCH", File.ReadAllText(report.Path));
        Assert.All(JobRunner.Run(job, dir.Path).Files, f => Assert.False(f.Written));

        job.Parameters["maxUv"] = -1;
        Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path));
        job.Parameters.Remove("maxUv");
        job.Parameters["maxPosition"] = -0.5;
        Assert.Contains("can't be negative", Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path)).Message);
        job.Parameters.Remove("maxPosition");

        // A dump inside a package isn't a plain file.
        var varPath = dir.File(Path.Combine("vam", "Someone.Dump.1.var"));
        using (var zip = System.IO.Compression.ZipFile.Open(varPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("meshdump.json").Open());
            writer.Write(MeshDump.ToJson(VamStyleDump(figure, uvSet)));
        }
        job.Inputs = [varPath + ":/meshdump.json", figurePath, uvPath];
        Assert.Contains("must be a plain file", Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path)).Message);
        job.Inputs = [dumpPath, figurePath];
        Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path));
        job.Inputs = [figurePath, figurePath, uvPath]; // a .dsf where the dump goes
        Assert.Contains("mesh-compare", Assert.Throws<JobException>(() => JobRunner.Run(job, dir.Path)).Message);
    }
}

/// <summary>vmtex mesh compare through Main.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class MeshDumpCliTests
{
    [Fact]
    public void Mesh_compare_prints_the_report_and_exits_3_when_they_differ()
    {
        using var dir = new TempDir();
        var (figurePath, uvPath) = SyntheticBody.Write(dir.File("daz"), midlineSeam: true);
        var (figure, uvSet) = (DsfReader.LoadGeometry(figurePath), DsfReader.LoadUvSet(uvPath));
        var data = MeshDumpTests.VamStyleDump(figure, uvSet);
        Directory.CreateDirectory(dir.File("vam"));
        var good = dir.File(Path.Combine("vam", "meshdump-good.json"));
        File.WriteAllText(good, MeshDump.ToJson(data));
        data.Uvs[0] += 0.05f;
        var bad = dir.File(Path.Combine("vam", "meshdump-bad.json"));
        File.WriteAllText(bad, MeshDump.ToJson(data));

        var console = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            Assert.Equal(0, Cli.Program.Main(["mesh", "compare", good, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("out")]));
            Assert.Contains("RESULT: MATCH", captured.ToString());
            Assert.Equal(Cli.Program.ExitFlagged, Cli.Program.Main(["mesh", "compare", bad, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("out"),
                "--save", dir.File("compare-job.json")]));
            Assert.Contains(MeshDumpComparison.DifferentLine, captured.ToString());
            Assert.True(File.Exists(dir.File("compare-job.json")));
            // --save never overwrites a job file.
            Assert.Equal(Cli.Program.ExitRefused, Cli.Program.Main(["mesh", "compare", good, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("out"),
                "--save", dir.File("compare-job.json")]));
            // A moved vertex: DIFFERENT with the default limit, MATCH with a generous --max-position.
            var moved = MeshDumpTests.VamStyleDump(figure, uvSet);
            moved.Positions[1] += 0.01f; // 1 cm
            var movedPath = dir.File(Path.Combine("vam", "meshdump-moved.json"));
            File.WriteAllText(movedPath, MeshDump.ToJson(moved));
            Assert.Equal(Cli.Program.ExitFlagged, Cli.Program.Main(["mesh", "compare", movedPath, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("out")]));
            Assert.Equal(0, Cli.Program.Main(["mesh", "compare", movedPath, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("out"), "--max-position", "2"]));
            // Generous limits: the same dump passes.
            Assert.Equal(0, Cli.Program.Main(["mesh", "compare", bad, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("out"), "--max-uv", "0.1"]));
            Assert.Equal(Cli.Program.ExitError, Cli.Program.Main(["mesh", "compare", good, "--uv", uvPath, "--out", dir.File("out")]));
            Assert.Equal(Cli.Program.ExitRefused, Cli.Program.Main(["mesh", "compare", good, "--figure", figurePath, "--uv", uvPath, "--out", dir.File("daz")]));
        }
        finally
        {
            Console.SetOut(console);
        }
    }
}

/// <summary>
/// A test that needs Genesis2Female.dsf and its Base Female UV set under samples/: skipped, not
/// failed, when samples/ or either file is missing (the comparison is optional).
/// </summary>
internal sealed class G2FSamplesFactAttribute : FactAttribute
{
    public const string FigureSuffix = "Genesis 2/Female/Genesis2Female.dsf";
    public const string UvSetSuffix = "Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf";

    public G2FSamplesFactAttribute()
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        else if (Find(FigureSuffix) is null || Find(UvSetSuffix) is null)
            Skip = $"samples/ has no {FigureSuffix} and {UvSetSuffix}.";
    }

    /// <summary>The first file under samples/ whose path ends with <paramref name="suffix"/>, or null.</summary>
    public static string? Find(string suffix) => Samples.Root is not { } root
        ? null
        : Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
}

/// <summary>
/// The comparison at full size on the user's own G2F files in samples/ (skipped when absent): a
/// dump built from the .dsf itself in VaM's layout must match it. Nothing derived is kept.
/// </summary>
[Collection(LargeImages.Name)]
public class MeshDumpRealFileTests(ITestOutputHelper output)
{
    [G2FSamplesFact]
    public void A_dump_built_from_Genesis2Female_Base_Female_matches_it()
    {
        var figure = DsfReader.LoadGeometry(G2FSamplesFactAttribute.Find(G2FSamplesFactAttribute.FigureSuffix)!);
        var uvSet = DsfReader.LoadUvSet(G2FSamplesFactAttribute.Find(G2FSamplesFactAttribute.UvSetSuffix)!);
        var dump = MeshDumpFile.Parse(MeshDump.ToJson(MeshDumpTests.VamStyleDump(figure, uvSet)), "meshdump-Base_Female.json");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = MeshDumpComparison.Compare(dump, figure, uvSet);
        output.WriteLine($"compared in {watch.ElapsedMilliseconds} ms");
        output.WriteLine(result.Describe());
        Assert.Contains("RESULT: MATCH", result.Describe());
    }
}
