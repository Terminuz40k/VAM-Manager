using VarManager.Core.TextureSets;
using VarManager.Textures.Cli;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>vmtex genitals tile (T11-8c) end to end through Main, on the procedural layout.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class GenitalsTileCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private (string Template, string Vam, string Torso) Inputs()
    {
        var (template, _, _) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        var vam = _temp.File("VaM");
        var femaleBase = FemaleBaseMaps.Folder(vam);
        Directory.CreateDirectory(Path.GetDirectoryName(femaleBase)!);
        Directory.Move(_temp.File(Path.Combine("in", "FemaleBase")), femaleBase);
        var torso = Path.Combine(Directory.CreateDirectory(_temp.File("set")).FullName, "Look_torso_D.png");
        ImageIO.SavePng(GenitalTileTests.TargetTorso(), torso);
        return (template, vam, torso);
    }

    private static (int Code, string Out, string Error) Vmtex(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var (previousOut, previousError) = (Console.Out, Console.Error);
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            return (Program.Main(args), output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    [Fact]
    public void Builds_the_tile_with_FemaleBase_when_no_donor_is_chosen_and_falls_back_from_a_gone_one()
    {
        var (template, vam, torso) = Inputs();

        var (code, text, _) = Vmtex("genitals", "tile", "--template", template, "--torso", torso, "--vam", vam, "--cache", _temp.File("cache"), "--out", _temp.File("out"));
        Assert.Equal(0, code);
        Assert.Contains($"donor: {GenitalDonorFinder.FemaleBaseName} ({GenitalDonorKeys.FemaleBase})", text);
        Assert.Single(Directory.GetFiles(_temp.File("out"), "Look_genitals_D_*.png"));
        Assert.Single(Directory.GetFiles(_temp.File("out"), "Look_genitals_review_*.png"));
        Assert.Single(Directory.GetFiles(_temp.File("out"), "Look_genitals_report_*.json"));

        var (gone, _, error) = Vmtex("genitals", "tile", "--template", template, "--torso", torso, "--vam", vam, "--cache", _temp.File("cache"),
            "--donor", "Nobody.Gone:/Custom/x/genitalsD.png", "--out", _temp.File("out2"));
        Assert.Equal(0, gone);
        Assert.Contains("isn't in the donor list any more", error);
    }

    [Fact]
    public void A_donor_file_is_used_and_save_keeps_a_job_that_runs_again()
    {
        var (template, vam, torso) = Inputs();
        var donor = Path.Combine(Directory.CreateDirectory(_temp.File(Path.Combine("donors", "Rosy"))).FullName, "genitalsD.png");
        ImageIO.SavePng(GenitalMaskTests.Genitals(), donor);
        var save = _temp.File(Path.Combine("jobs", "tile.json"));

        var (code, text, _) = Vmtex("genitals", "tile", "--template", template, "--torso", torso, "--vam", vam, "--cache", _temp.File("cache"),
            "--donor", donor, "--name", "Rosy_genitals", "--out", _temp.File("out"), "--save", save);

        Assert.Equal(0, code);
        Assert.Contains("donor: genitalsD", text);
        var job = JobFile.Load(save);
        Assert.Equal(GenitalsTileJob.TypeName, job.Type);
        Assert.All(job.Inputs, i => Assert.False(Path.IsPathRooted(i), i));
        Assert.False(Path.IsPathRooted(job.Output));
        Assert.Single(Directory.GetFiles(_temp.File("out"), "Rosy_genitals_D_*.png"));
    }
}
