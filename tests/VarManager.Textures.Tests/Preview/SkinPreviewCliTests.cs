using VarManager.Core.SkinPresets;
using VarManager.Textures.Cli;

namespace VarManager.Textures.Tests.Preview;

/// <summary>T13-5: vmtex preview's checks before it renders (the render itself is in <see cref="SkinPreviewReview"/>).</summary>
public class SkinPreviewCliTests
{
    [Fact]
    public void Preview_needs_the_figure()
    {
        using var temp = new TempDir();
        var preset = temp.File("Preset_x.vap");
        SkinPreset.Create("Female 1").Save(preset);
        Assert.Equal(Program.ExitError, Program.Main(["preview", preset, "--out", temp.File("out")]));
    }

    [Fact]
    public void Preview_refuses_an_output_folder_inside_an_input_folder()
    {
        using var temp = new TempDir();
        var preset = temp.File("Preset_x.vap");
        SkinPreset.Create("Female 1").Save(preset);
        var code = Program.Main(["preview", preset, "--figure", temp.File("fig.dsf"), "--uv", temp.File("uv.dsf"), "--out", temp.File("out")]);
        Assert.Equal(Program.ExitRefused, code);
        Assert.False(Directory.Exists(temp.File("out")));
    }
}
