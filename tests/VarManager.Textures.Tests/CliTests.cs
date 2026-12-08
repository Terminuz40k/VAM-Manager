using VarManager.Fixtures;
using VarManager.Textures.Cli;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>vmtex end to end through Main: exit codes and the files it leaves.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class CliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Job_new_then_run_twice_gives_the_same_files()
    {
        var input = _temp.File(Path.Combine("in", "torsoD.png"));
        ImageIO.SavePng(JobTests.Gradient(10, 10, 3), input);
        var jobPath = _temp.File("job.json");

        Assert.Equal(0, Program.Main(["job", "new", "resave", input, "--out", _temp.File("out"), "--param", "bitDepth=16", "--seed", "3", "--save", jobPath]));
        var job = JobFile.Load(jobPath);
        Assert.Equal(16, new JobParameters(job.Parameters).GetInt("bitDepth", 8));
        Assert.Equal(3, job.Seed);

        Assert.Equal(0, Program.Main(["run", jobPath]));
        var first = Directory.GetFiles(_temp.File("out")).Order().Select(File.ReadAllBytes).ToList();
        Assert.Equal(0, Program.Main(["run", jobPath]));
        var second = Directory.GetFiles(_temp.File("out")).Order().Select(File.ReadAllBytes).ToList();

        Assert.Equal(2, first.Count);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Job_new_refuses_to_overwrite_a_job_file()
    {
        var jobPath = _temp.File("job.json");
        File.WriteAllText(jobPath, "mine");

        Assert.Equal(Program.ExitRefused, Program.Main(["job", "new", "resave", "a.png", "--out", _temp.File("out"), "--save", jobPath]));
        Assert.Equal("mine", File.ReadAllText(jobPath));
    }

    [Fact]
    public void Resave_refuses_an_input_folder_or_a_var_with_exit_code_2()
    {
        var input = _temp.File(Path.Combine("in", "torsoD.png"));
        ImageIO.SavePng(JobTests.Gradient(10, 10, 3), input);
        var var = new VarBuilder("A", "Skin", 1).AddTexture("t").Build(_temp.Path);

        Assert.Equal(Program.ExitRefused, Program.Main(["resave", input, "--out", _temp.File("in")]));
        Assert.Equal(Program.ExitRefused, Program.Main(["resave", input, "--out", Path.Combine(var, "x")]));
        Assert.Single(Directory.GetFiles(_temp.File("in")));
    }

    [Fact]
    public void Resave_reads_from_a_package_by_reference()
    {
        new VarBuilder("A", "Skin", 1)
            .AddFile("Custom/Atom/Person/Textures/A/torsoD.png", ImageIO.EncodePng(JobTests.Gradient(10, 10, 3)))
            .Build(_temp.File("packages"));

        Assert.Equal(0, Program.Main(["resave", "A.Skin.1:/Custom/Atom/Person/Textures/A/torsoD.png", "--out", _temp.File("out"), "--16", "--packages", _temp.File("packages")]));

        var png = Assert.Single(Directory.GetFiles(_temp.File("out"), "torsoD_*.png"));
        Assert.Equal(16, ImageIO.Load(png).BitDepth);
    }

    [Fact]
    public void Sheet_writes_into_out_review_by_default()
    {
        var normal = _temp.File(Path.Combine("in", "bumpN.png"));
        ImageIO.SavePng(Normals.NormalSlopes.Encode(ReviewSheetTests.Bump(32)), normal);
        var work = _temp.File("work");
        Directory.CreateDirectory(work);
        var before = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = work;
            Assert.Equal(0, Program.Main(["sheet", "relit", normal, "--param", "cell=64"]));
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }
        Assert.Single(Directory.GetFiles(Path.Combine(work, "out", "review", "sheet"), "bumpN_relit_*.png"));

        Assert.Equal(0, Program.Main(["sheet", "compare", normal, normal, "--param", "map=normal", "--out", _temp.File("cmp")]));
        Assert.Single(Directory.GetFiles(_temp.File("cmp"), "bumpN_compare_*.png"));
        Assert.Equal(Program.ExitError, Program.Main(["sheet", "nope", normal]));
        Assert.Equal(Program.ExitRefused, Program.Main(["sheet", "relit", normal, "--out", _temp.File("in")]));
    }

    [Fact]
    public void Bad_commands_and_bad_jobs_exit_with_1()
    {
        Assert.Equal(Program.ExitError, Program.Main([]));
        Assert.Equal(Program.ExitError, Program.Main(["resave", "a.png"]));
        Assert.Equal(Program.ExitError, Program.Main(["run", _temp.File("missing.json")]));
        File.WriteAllText(_temp.File("bad.json"), "{ not json");
        Assert.Equal(Program.ExitError, Program.Main(["run", _temp.File("bad.json")]));
    }
}
