using VarManager.Textures.Cli;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests.Converter;

/// <summary>vmtex eyes-radial (T11-12) through Main: the confirmation step needs no DAZ files.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class EyeRadialCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private (int Code, string Text) Main(params string[] args)
    {
        var console = new StringWriter();
        var (previous, previousError) = (Console.Out, Console.Error);
        Console.SetOut(console);
        Console.SetError(console);
        try
        {
            return (Program.Main(args), console.ToString());
        }
        finally
        {
            Console.SetOut(previous);
            Console.SetError(previousError);
        }
    }

    private string Loose()
    {
        Directory.CreateDirectory(_temp.File("in"));
        var path = _temp.File(Path.Combine("in", "loose_iris.png"));
        var eye = SyntheticIris.Eye(196, 206, 50, 200, 200, 150);
        ImageIO.SavePng(SyntheticIris.Paint(400, 400, (0.95f, 0.95f, 0.95f), [new SyntheticIris.Iris(eye, (0.25f, 0.42f, 0.62f))]), path);
        return path;
    }

    [Fact]
    public void Without_confirm_it_prints_the_fitted_circles_and_draws_them_and_saves_the_job()
    {
        var input = Loose();
        var save = _temp.File("eyes.job.json");

        var (code, text) = Main("eyes-radial", input, "--out", _temp.File("out"), "--save", save);

        Assert.True(code == 0, text);
        Assert.Contains("as --circles:", text);
        Assert.Contains(Directory.GetFiles(_temp.File("out")), f => Path.GetFileName(f).StartsWith("loose_iris_eyes_circles_", StringComparison.Ordinal));
        Assert.DoesNotContain(Directory.GetFiles(_temp.File("out")), f => Path.GetFileName(f).StartsWith("loose_iris_eyes_D_", StringComparison.Ordinal));
        Assert.Contains("\"circles\"", File.ReadAllText(save));
    }

    [Fact]
    public void Given_circles_are_used_as_given_and_confirm_needs_the_daz_folder()
    {
        var input = Loose();

        var (code, text) = Main("eyes-radial", input, "--out", _temp.File("out"), "--circles", "196,206,50,200,200,150");
        Assert.True(code == 0, text);
        Assert.Contains("Circles given", text);
        Assert.Contains("\"196,206,50,200,200,150\"", text);

        var (failed, _) = Main("eyes-radial", input, "--out", _temp.File("out2"), "--circles", "196,206,50,200,200,150", "--confirm");
        Assert.NotEqual(0, failed);
    }
}
