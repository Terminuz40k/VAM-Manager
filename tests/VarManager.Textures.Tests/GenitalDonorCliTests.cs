using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
using VarManager.Textures.Cli;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>vmtex genitals donors (T11-8b) end to end through Main.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class GenitalDonorCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A VaM folder with the synthetic FemaleBase maps; returns the template and the VaM folder.</summary>
    private (string Template, string Vam) VamWithFemaleBase()
    {
        var (template, _, _) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        var vam = _temp.File("VaM");
        var femaleBase = FemaleBaseMaps.Folder(vam);
        Directory.CreateDirectory(Path.GetDirectoryName(femaleBase)!);
        Directory.Move(_temp.File(Path.Combine("in", "FemaleBase")), femaleBase);
        return (template, vam);
    }

    [Fact]
    public void Lists_FemaleBase_and_the_donors_of_the_settings_and_writes_the_sheet()
    {
        var (template, vam) = VamWithFemaleBase();
        var added = Directory.CreateDirectory(_temp.File(Path.Combine("donors", "Rosy"))).FullName;
        ImageIO.SavePng(GenitalMaskTests.Genitals(), Path.Combine(added, "genitalsD.png"));
        var torsoDonor = Directory.CreateDirectory(_temp.File(Path.Combine("more", "Torso"))).FullName;
        ImageIO.SavePng(GenitalMaskTests.Torso(), Path.Combine(torsoDonor, "genitalsD.png"));
        var data = Directory.CreateDirectory(_temp.File("VarManagerData")).FullName;
        var store = new SettingsStore(data);
        var settings = store.Load().Value;
        settings.Folders.VamRoot = vam;
        settings.Genitals.AddedDonors = [_temp.File("donors")];
        settings.Genitals.DefaultDonor = Path.Combine(added, "genitalsD.png");
        store.Save(settings);

        var console = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(console);
        int code;
        try
        {
            code = Program.Main(["genitals", "donors", "--template", template, "--data", data, "--add", torsoDonor, "--out", _temp.File("out")]);
        }
        finally
        {
            Console.SetOut(previous);
        }

        Assert.Equal(0, code);
        var text = console.ToString();
        Assert.Contains("[ok] " + GenitalDonorFinder.FemaleBaseName, text);
        Assert.Contains("[ok] Rosy", text);
        Assert.Contains("[REJECTED] Torso", text);
        Assert.Contains("genitals tile donor: Rosy", text);
        Assert.True(File.Exists(_temp.File(Path.Combine("out", "genital-donors.png"))));
        Assert.True(File.Exists(_temp.File(Path.Combine("out", "genital-donors.txt"))));
        // Results and thumbnails go to the data folder's cache, nothing next to the donors.
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(data, "TextureCache", GenitalDonorCatalog.CacheFolderName), "*.png"));
        Assert.Single(Directory.GetFiles(added));
    }

    [Fact]
    public void Needs_a_template_a_VaM_folder_and_a_cache_and_refuses_an_output_in_an_input()
    {
        var (template, vam) = VamWithFemaleBase();

        Assert.Equal(Program.ExitError, Program.Main(["genitals", "donors", "--vam", vam, "--cache", _temp.File("c")]));
        Assert.Equal(Program.ExitError, Program.Main(["genitals", "donors", "--template", template, "--cache", _temp.File("c")]));
        Assert.Equal(Program.ExitError, Program.Main(["genitals", "donors", "--template", template, "--vam", vam]));
        Assert.Equal(Program.ExitRefused, Program.Main(["genitals", "donors", "--template", template, "--vam", vam, "--cache", _temp.File("c"),
            "--out", Path.Combine(FemaleBaseMaps.Folder(vam), "out")]));
        Assert.False(Directory.Exists(Path.Combine(FemaleBaseMaps.Folder(vam), "out")));
    }
}
