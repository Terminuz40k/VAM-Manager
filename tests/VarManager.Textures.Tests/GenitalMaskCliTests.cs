using VarManager.Textures.Cli;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>vmtex genitals masks (T11-8a) end to end through Main.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class GenitalMaskCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Saves_a_job_with_relative_paths_and_runs_it_from_a_VaM_folder()
    {
        // A VaM folder holding the synthetic FemaleBase maps.
        var (template, _, _) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        var vam = _temp.File("VaM");
        var femaleBase = VarManager.Textures.Genitals.FemaleBaseMaps.Folder(vam);
        Directory.CreateDirectory(Path.GetDirectoryName(femaleBase)!);
        Directory.Move(_temp.File(Path.Combine("in", "FemaleBase")), femaleBase);
        var jobPath = _temp.File(Path.Combine("jobs", "genitals.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(jobPath)!);

        Assert.Equal(0, Program.Main(["genitals", "masks", "--template", template, "--vam", vam, "--out", _temp.File("out"),
            "--cache", _temp.File("cache"), "--res", "256", "--no-sheet", "--save", jobPath]));

        var job = JobFile.Load(jobPath);
        Assert.All(job.Inputs.Append(job.Output), p => Assert.False(Path.IsPathRooted(p), p));
        var parameters = new JobParameters(job.Parameters);
        Assert.False(Path.IsPathRooted(parameters.GetString("femaleBase", null)));
        Assert.False(Path.IsPathRooted(parameters.GetString("cache", null)));
        Assert.Equal(256, parameters.GetInt("resolution", 0));
        Assert.Equal(6, Directory.GetFiles(_temp.File("out")).Length); // four masks, report, job copy

        // Run again from the saved job: the same files.
        var before = Directory.GetFiles(_temp.File("out")).Order().ToList();
        Assert.Equal(0, Program.Main(["run", jobPath]));
        Assert.Equal(before, Directory.GetFiles(_temp.File("out")).Order().ToList());
    }

    [Fact]
    public void Needs_a_template_and_a_VaM_folder()
    {
        Assert.Equal(Program.ExitError, Program.Main(["genitals", "masks", "--out", _temp.File("out")]));
        Assert.Equal(Program.ExitError, Program.Main(["genitals", "masks", "--template", _temp.File("t.png"), "--out", _temp.File("out")]));
        Assert.False(Directory.Exists(_temp.File("out")));
    }
}
