using System.Security.Cryptography;
using System.Text.Json;
using VarManager.Fixtures;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

public class JobTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // --- determinism -------------------------------------------------------------------------

    [Fact]
    public void Same_job_twice_gives_byte_identical_outputs()
    {
        var a = WritePng("inputs", "torsoD.png", Gradient(37, 23, 3));
        var b = WritePng("inputs", "faceN.png", Gradient(16, 16, 4));
        var job = Job(ResaveJob.TypeName, _temp.File("out1"), a, b);
        job.Seed = 1234;

        var first = JobRunner.Run(job, _temp.Path);
        job.Output = _temp.File("out2");
        var second = JobRunner.Run(job, _temp.Path);

        Assert.Equal(3, first.Files.Count);
        var names1 = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        var names2 = second.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Equal(names1.Where(n => n.EndsWith(".png")), names2.Where(n => n.EndsWith(".png")));
        foreach (var (one, two) in first.Files.Zip(second.Files).Where(p => p.First.Path.EndsWith(".png")))
            Assert.Equal(File.ReadAllBytes(one.Path), File.ReadAllBytes(two.Path));
    }

    [Fact]
    public void Running_a_job_file_again_into_the_same_folder_skips_identical_files()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(20, 10, 3));
        var jobPath = _temp.File("job.json");
        Job(ResaveJob.TypeName, _temp.File("out"), input).Save(jobPath);

        var first = JobRunner.RunFile(jobPath);
        var bytes = first.Files.Select(f => File.ReadAllBytes(f.Path)).ToList();
        var second = JobRunner.RunFile(jobPath);

        Assert.All(first.Files, f => Assert.True(f.Written));
        Assert.All(second.Files, f => Assert.False(f.Written));
        Assert.Equal(first.Files.Select(f => f.Path), second.Files.Select(f => f.Path));
        Assert.Equal(bytes, second.Files.Select(f => File.ReadAllBytes(f.Path)).ToList());
    }

    [SamplesFact]
    public void Real_sample_resaves_identically_twice()
    {
        var sample = Samples.Find("Genesis2female", "*.jpg");
        Assert.NotNull(sample);
        var job = Job(ResaveJob.TypeName, _temp.File("a"), sample);
        var first = JobRunner.Run(job, _temp.Path);
        job.Output = _temp.File("b");
        var second = JobRunner.Run(job, _temp.Path);

        Assert.Equal(File.ReadAllBytes(first.Files[0].Path), File.ReadAllBytes(second.Files[0].Path));
    }

    // --- output names and the job copy --------------------------------------------------------

    [Fact]
    public void Outputs_are_named_after_the_input_with_six_hex_of_the_content_hash()
    {
        var input = WritePng("inputs", "torso_D.png", Gradient(8, 8, 3));

        var result = JobRunner.Run(Job(ResaveJob.TypeName, _temp.File("out"), input), _temp.Path);

        var png = result.Files[0].Path;
        var bytes = File.ReadAllBytes(png);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..6];
        Assert.Equal($"torso_D_{hash}.png", Path.GetFileName(png));
        Assert.Equal(Path.GetFullPath(_temp.File("out")), Path.GetDirectoryName(png));
    }

    [Fact]
    public void A_copy_of_the_job_with_absolute_paths_goes_next_to_the_outputs()
    {
        WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var jobPath = _temp.File("job.json");
        File.WriteAllText(jobPath, """
            { "schemaVersion": 1, "type": "resave", "inputs": ["inputs/torsoD.png"], "output": "out", "seed": 5 }
            """);

        var result = JobRunner.RunFile(jobPath);

        var copy = result.Files[^1].Path;
        Assert.Matches(@"^job_[0-9a-f]{6}\.json$", Path.GetFileName(copy));
        var saved = JobFile.Load(copy);
        Assert.Equal("resave", saved.Type);
        Assert.Equal(5, saved.Seed);
        Assert.Equal([Path.GetFullPath(_temp.File(Path.Combine("inputs", "torsoD.png")))], saved.Inputs);
        Assert.Equal(Path.GetFullPath(_temp.File("out")), saved.Output);
    }

    [Fact]
    public void Resave_writes_16_bit_when_asked_and_keeps_the_pixels()
    {
        var source = Gradient(12, 9, 3);
        var input = WritePng("inputs", "torsoD.png", source);
        var job = Job(ResaveJob.TypeName, _temp.File("out"), input);
        job.Parameters["bitDepth"] = "16";

        var result = JobRunner.Run(job, _temp.Path);

        var loaded = ImageIO.Load(result.Files[0].Path);
        Assert.Equal(16, loaded.BitDepth);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < source.PixelCount; i++)
                Assert.Equal(ImageIO.Quantize8(source[c][i]), ImageIO.Quantize8(loaded.Image[c][i]));
        }
    }

    [Fact]
    public void Never_overwrites_a_different_file_with_the_same_name()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var job = Job(ResaveJob.TypeName, _temp.File("out"), input);
        var first = JobRunner.Run(job, _temp.Path);
        File.WriteAllText(first.Files[0].Path, "something else");

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Equal("something else", File.ReadAllText(first.Files[0].Path));
    }

    // --- refusals ------------------------------------------------------------------------------

    [Fact]
    public void Refuses_to_write_into_an_input_folder_or_below_it()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var folder = Path.GetDirectoryName(input)!;

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(ResaveJob.TypeName, folder, input), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(ResaveJob.TypeName, folder.ToUpperInvariant() + "\\", input), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(ResaveJob.TypeName, Path.Combine(folder, "sub", "out"), input), _temp.Path));
        Assert.Equal(["torsoD.png"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void A_sibling_folder_with_a_similar_name_is_allowed()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));

        var result = JobRunner.Run(Job(ResaveJob.TypeName, _temp.File("inputs-out"), input), _temp.Path);

        Assert.Equal(2, result.Files.Count);
    }

    [Theory]
    [InlineData(@"A.Skin.1.var")]
    [InlineData(@"A.Skin.1.var\Custom")]
    [InlineData(@"elsewhere\B.Thing.2.VAR\x")]
    public void Refuses_to_write_into_a_var(string output)
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        new VarBuilder("A", "Skin", 1).AddTexture("t").Build(_temp.Path);

        var ex = Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(ResaveJob.TypeName, _temp.File(output), input), _temp.Path));
        Assert.Contains(".var", ex.Message);
    }

    [Fact]
    public void Refuses_a_var_extension_for_an_output_file()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var job = Job("writes-var", _temp.File("out"), input);
        var registry = new JobRegistry().Register(new WritesVar());

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, _temp.Path, registry));
        Assert.Empty(Directory.Exists(_temp.File("out")) ? Directory.GetFiles(_temp.File("out"), "*.var") : []);
    }

    [Fact]
    public void Refuses_to_write_next_to_a_package_input_or_into_the_packages_folder()
    {
        var packages = _temp.File("AddonPackages");
        var var = new VarBuilder("A", "Skin", 12).AddFile("Custom/Atom/Person/Textures/A/torsoD.png", ImageIO.EncodePng(Gradient(8, 8, 3))).Build(Path.Combine(packages, "sub"));

        var byPath = Job(ResaveJob.TypeName, Path.GetDirectoryName(var)!, var + ":/Custom/Atom/Person/Textures/A/torsoD.png");
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(byPath, _temp.Path));

        var byReference = Job(ResaveJob.TypeName, Path.Combine(packages, "generated"), "A.Skin.12:/Custom/Atom/Person/Textures/A/torsoD.png");
        byReference.Packages = packages;
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(byReference, _temp.Path));
        Assert.False(Directory.Exists(Path.Combine(packages, "generated")));
    }

    [Fact]
    public void Refuses_the_packages_folder_for_a_var_path_input_too()
    {
        var packages = _temp.File("AddonPackages");
        var var = new VarBuilder("A", "Skin", 1).AddFile("Custom/t.png", ImageIO.EncodePng(Gradient(8, 8, 3))).Build(Path.Combine(packages, "sub"));
        var job = Job(ResaveJob.TypeName, Path.Combine(packages, "gen"), var + ":/Custom/t.png");
        job.Packages = packages;

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, _temp.Path));
        Assert.False(Directory.Exists(Path.Combine(packages, "gen")));
    }

    [Fact]
    public void Refuses_an_output_that_reaches_the_input_folder_through_a_link()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var link = _temp.File("alias");
        try
        {
            Directory.CreateSymbolicLink(link, Path.GetDirectoryName(input)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // symbolic links need developer mode or admin rights on Windows
        }

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(ResaveJob.TypeName, link, input), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(ResaveJob.TypeName, Path.Combine(link, "sub"), input), _temp.Path));
    }

    [Fact]
    public void Refuses_an_unknown_parameter_before_writing_anything()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var job = Job(ResaveJob.TypeName, _temp.File("out"), input);
        job.Parameters["bitdepht"] = 16;

        var ex = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains("bitdepht", ex.Message);
        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void The_job_copy_records_the_concrete_package_and_input_hash()
    {
        var packages = _temp.File("AddonPackages");
        var bytes = ImageIO.EncodePng(Gradient(8, 8, 3));
        new VarBuilder("A", "Skin", 1).AddFile("Custom/t.png", bytes).Build(packages);
        var newest = new VarBuilder("A", "Skin", 2).AddFile("Custom/t.png", bytes).Build(packages);
        var job = Job(ResaveJob.TypeName, _temp.File("out"), "A.Skin.latest:/Custom/t.png");
        job.Packages = packages;

        var result = JobRunner.Run(job, _temp.Path);

        var copy = JobFile.Load(result.Files[^1].Path);
        Assert.Equal(["A.Skin.latest:/Custom/t.png"], copy.Inputs);
        var resolved = Assert.Single(copy.ResolvedInputs!);
        Assert.Equal(newest, resolved.Package, ignoreCase: true);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), resolved.Sha256);
    }

    // --- package inputs ------------------------------------------------------------------------

    [Fact]
    public void Inputs_can_be_var_paths_or_references_and_give_the_same_output_as_the_plain_file()
    {
        var image = Gradient(19, 11, 3);
        var plain = WritePng("loose", "torsoD.png", image);
        var packages = _temp.File("AddonPackages");
        var var = new VarBuilder("A", "Skin", 12)
            .AddFile("Custom/Atom/Person/Textures/A/torsoD.png", File.ReadAllBytes(plain))
            .Build(packages);

        var fromFile = JobRunner.Run(Job(ResaveJob.TypeName, _temp.File("o1"), plain), _temp.Path);
        var fromVar = JobRunner.Run(Job(ResaveJob.TypeName, _temp.File("o2"), var + ":/custom/atom/person/textures/a/TORSOD.png"), _temp.Path);
        var byReference = Job(ResaveJob.TypeName, _temp.File("o3"), "A.Skin.latest:/Custom/Atom/Person/Textures/A/torsoD.png");
        byReference.Packages = packages;
        var fromReference = JobRunner.Run(byReference, _temp.Path);

        var expected = File.ReadAllBytes(fromFile.Files[0].Path);
        Assert.Equal(expected, File.ReadAllBytes(fromVar.Files[0].Path));
        Assert.Equal(expected, File.ReadAllBytes(fromReference.Files[0].Path));
        Assert.Equal(Path.GetFileName(fromFile.Files[0].Path), Path.GetFileName(fromReference.Files[0].Path));
    }

    [Fact]
    public void A_reference_without_a_packages_folder_or_a_missing_input_is_a_clear_error()
    {
        var job = Job(ResaveJob.TypeName, _temp.File("out"), "A.Skin.12:/Custom/x.png");
        var ex = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains("packages", ex.Message);

        Assert.Throws<JobException>(() => JobRunner.Run(Job(ResaveJob.TypeName, _temp.File("out"), _temp.File("nope.png")), _temp.Path));
    }

    // --- the job file ----------------------------------------------------------------------------

    [Fact]
    public void Job_files_are_read_leniently_and_round_trip()
    {
        var job = JobFile.Parse("""
            // a hand-written job
            { "SchemaVersion": "1", "type": "Resave", "inputs": ["a.png",], "seed": "7",
              "parameters": { "bitDepth": 16, "note": "x" }, "output": "out", }
            """);

        Assert.Equal("Resave", job.Type);
        Assert.Equal(7, job.Seed);
        Assert.Equal(["a.png"], job.Inputs);
        Assert.Equal(16, new JobParameters(job.Parameters).GetInt("BITDEPTH", 8));
        var again = JobFile.Parse(job.ToJson());
        Assert.Equal(job.ToJson(), again.ToJson());
        Assert.Contains("\"schemaVersion\": 1", job.ToJson());
        Assert.Contains("\"toolVersion\"", job.ToJson());
    }

    [Fact]
    public void A_newer_schema_or_an_unknown_type_is_refused_with_a_reason()
    {
        Assert.Contains("schema version 99", Assert.Throws<JobException>(() => JobFile.Parse("""{ "schemaVersion": 99 }""")).Message);
        var ex = Assert.Throws<JobException>(() => JobRunner.Run(Job("sharpen-everything", _temp.File("out")), _temp.Path));
        Assert.Contains("resave", ex.Message);
        Assert.Throws<JsonException>(() => JobFile.Parse("not json"));
    }

    [Fact]
    public void Bad_parameters_are_errors()
    {
        var input = WritePng("inputs", "torsoD.png", Gradient(8, 8, 3));
        var job = Job(ResaveJob.TypeName, _temp.File("out"), input);
        job.Parameters["bitDepth"] = 12;

        Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
    }

    // --- helpers -------------------------------------------------------------------------------

    private static JobFile Job(string type, string output, params string[] inputs) =>
        new() { Type = type, Output = output, Inputs = [.. inputs] };

    private string WritePng(string folder, string name, PlanarImage image)
    {
        var path = Path.Combine(_temp.Path, folder, name);
        ImageIO.SavePng(image, path);
        return path;
    }

    /// <summary>A smooth procedural image with a different ramp per channel.</summary>
    internal static PlanarImage Gradient(int width, int height, int channels)
    {
        var image = new PlanarImage(width, height, channels);
        for (var c = 0; c < channels; c++)
        {
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                    image.Set(c, x, y, (x * (c + 1) + y * (3 - c % 3)) % 97 / 96f);
            }
        }
        return image;
    }

    private sealed class WritesVar : IJobHandler
    {
        public string Type => "writes-var";

        public void Run(JobContext context) => context.Output.Write("evil", ".var", [1, 2, 3]);
    }
}
