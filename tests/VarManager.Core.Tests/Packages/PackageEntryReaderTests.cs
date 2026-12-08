using System.Text;
using VarManager.Core.Packages;
using VarManager.Core.Shared;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Packages;

public class PackageEntryReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Parses_a_var_path_with_an_entry()
    {
        Assert.True(PackageEntryReader.TryParse(@"C:\lib\A.Skin.12.var:/Custom/Atom/Person/Textures/A/torsoD.jpg", out var p));

        Assert.Equal(@"C:\lib\A.Skin.12.var", p!.VarPath);
        Assert.Null(p.Reference);
        Assert.Equal("Custom/Atom/Person/Textures/A/torsoD.jpg", p.Entry);
        Assert.Equal("torsoD.jpg", p.EntryFileName);
    }

    [Theory]
    [InlineData("A.Skin.12:/Custom/x.jpg", "A.Skin.12")]
    [InlineData("A.Skin.latest:/Custom/x.jpg", "A.Skin.latest")]
    [InlineData(@"A.Skin.min3:\Custom\x.jpg", "A.Skin.min3")]
    public void Parses_a_package_reference_with_an_entry(string text, string reference)
    {
        Assert.True(PackageEntryReader.TryParse(text, out var p));

        Assert.Null(p!.VarPath);
        Assert.Equal(reference, p.Reference!.ToString());
        Assert.Equal("Custom/x.jpg", p.Entry);
    }

    [Theory]
    [InlineData(@"C:\textures\torsoD.jpg")]
    [InlineData("C:/textures/torsoD.jpg")]
    [InlineData(@"textures\torsoD.jpg")]
    [InlineData("SELF:/Custom/x.jpg")]
    [InlineData("A.Skin.12:/")]
    [InlineData("")]
    public void Plain_paths_and_incomplete_package_paths_are_not_package_paths(string text)
    {
        Assert.False(PackageEntryReader.TryParse(text, out _));
    }

    [Fact]
    public void Opens_an_entry_case_insensitively_and_leaves_the_package_unchanged()
    {
        var var = new VarBuilder("A", "Skin", 1)
            .AddFile("Custom/Atom/Person/Textures/A/torsoD.jpg", "torso pixels")
            .Build(_temp.Path);
        var before = File.ReadAllBytes(var);

        using var stream = PackageEntryReader.Open(var, "/custom/atom/person/textures/a/TORSOD.JPG");

        Assert.Equal("torso pixels", Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(0, stream.Position);
        Assert.Equal(before, File.ReadAllBytes(var));
    }

    [Fact]
    public void A_missing_entry_names_the_package_and_the_entry()
    {
        var var = new VarBuilder("A", "Skin", 1).AddTexture("torsoD").Build(_temp.Path);

        var ex = Assert.Throws<FileNotFoundException>(() => PackageEntryReader.Open(var, "Custom/nope.jpg"));

        Assert.Contains("A.Skin.1.var", ex.Message);
        Assert.Contains("Custom/nope.jpg", ex.Message);
    }

    [Fact]
    public void A_missing_package_and_a_broken_zip_give_clear_errors()
    {
        Assert.Throws<FileNotFoundException>(() => PackageEntryReader.Open(_temp.Combine("A.Gone.1.var"), "meta.json"));

        var broken = new VarBuilder("A", "Broken", 1).AsBrokenZip().Build(_temp.Path);
        var ex = Assert.Throws<InvalidDataException>(() => PackageEntryReader.Open(broken, "meta.json"));
        Assert.Contains("A.Broken.1.var", ex.Message);
    }

    [Fact]
    public void Finds_the_package_for_a_reference_in_subfolders()
    {
        new VarBuilder("A", "Skin", 1).AddTexture("t").Build(_temp.Combine("x"));
        var v3 = new VarBuilder("A", "Skin", 3).AddTexture("t").Build(_temp.Combine("y", "deeper"));
        var v2 = new VarBuilder("a", "skin", 2).AddTexture("t").Build(_temp.Path);
        new VarBuilder("A", "Other", 9).AddTexture("t").Build(_temp.Path);

        Assert.Equal(v2, PackageEntryReader.FindPackage(_temp.Path, Ref("A.Skin.2")));
        Assert.Equal(v3, PackageEntryReader.FindPackage(_temp.Path, Ref("A.Skin.latest")));
        Assert.Equal(v3, PackageEntryReader.FindPackage(_temp.Path, Ref("A.Skin.min2")));
        Assert.Null(PackageEntryReader.FindPackage(_temp.Path, Ref("A.Skin.4")));
    }

    [Fact]
    public void Opens_a_reference_through_a_packages_folder()
    {
        new VarBuilder("A", "Skin", 12).AddFile("Custom/Atom/Person/Textures/A/faceD.jpg", "face").Build(_temp.Combine("AddonPackages"));
        Assert.True(PackageEntryReader.TryParse("A.Skin.12:/Custom/Atom/Person/Textures/A/faceD.jpg", out var p));

        using var stream = PackageEntryReader.Open(p!, _temp.Combine("AddonPackages"));

        Assert.Equal("face", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void A_reference_without_a_packages_folder_or_match_is_an_error()
    {
        Assert.True(PackageEntryReader.TryParse("A.Skin.12:/Custom/x.jpg", out var p));

        Assert.Throws<ArgumentException>(() => PackageEntryReader.Open(p!, null));
        var ex = Assert.Throws<FileNotFoundException>(() => PackageEntryReader.Open(p!, _temp.Path));
        Assert.Contains("A.Skin.12", ex.Message);
    }

    private static PackageReference Ref(string text)
    {
        Assert.True(PackageReference.TryParse(text, out var r, out _));
        return r;
    }
}
