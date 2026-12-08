using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

public class OutputGuardTests
{
    [Fact]
    public void Output_in_the_input_folder_or_below_is_refused()
    {
        using var dir = new TempDir();
        var input = dir.File("a.png");
        Assert.Throws<InvalidOperationException>(() => OutputGuard.EnsureOutsideInputs(dir.File("b.png"), input));
        Assert.Throws<InvalidOperationException>(() => OutputGuard.EnsureOutsideInputs(Path.Combine(dir.Path, "sub", "deeper", "b.png"), input));
        Assert.Throws<InvalidOperationException>(() => OutputGuard.EnsureOutsideInputs(dir.File("B.PNG").ToUpperInvariant(), input));
    }

    [Fact]
    public void Output_in_a_sibling_folder_with_a_shared_prefix_is_allowed()
    {
        using var dir = new TempDir();
        var input = Path.Combine(dir.Path, "in", "a.png");
        OutputGuard.EnsureOutsideInputs(Path.Combine(dir.Path, "in-out", "b.png"), input);
        OutputGuard.EnsureOutsideInputs(Path.Combine(dir.Path, "b.png"), input);
    }

    [Fact]
    public void Output_through_a_junction_into_the_input_folder_is_refused()
    {
        using var dir = new TempDir();
        var inputFolder = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        var link = Path.Combine(dir.Path, "alias");
        try
        {
            Directory.CreateSymbolicLink(link, inputFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // creating symbolic links needs developer mode or admin rights on Windows
        }
        Assert.Throws<InvalidOperationException>(() =>
            OutputGuard.EnsureOutsideInputs(Path.Combine(link, "b.png"), Path.Combine(inputFolder, "a.png")));
    }
}
