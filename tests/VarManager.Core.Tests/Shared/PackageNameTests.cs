using VarManager.Core.Shared;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Shared;

public class PackageNameTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("Northlight.Mira_Look.4.var", "Northlight", "Mira_Look", 4)]
    [InlineData("Velvetbox.Studio_Lights.11.var", "Velvetbox", "Studio_Lights", 11)]
    [InlineData("kestrel.hana.3.VAR", "kestrel", "hana", 3)]
    [InlineData("A.B.0.var", "A", "B", 0)]
    [InlineData("Some Creator.Look With Spaces.2.var", "Some Creator", "Look With Spaces", 2)]
    [InlineData("Creator.Pkg.007.var", "Creator", "Pkg", 7)]
    [InlineData(@"D:\VAM backup\Kestrel\Kestrel.Hana.3.var", "Kestrel", "Hana", 3)]
    [InlineData("AddonPackages/Looks/Kestrel.Hana.3.var", "Kestrel", "Hana", 3)]
    public void Valid_file_names_parse(string fileName, string creator, string package, int version)
    {
        Assert.True(PackageName.TryParseFileName(fileName, out var name, out var error), error);

        Assert.Equal(creator, name.Creator);
        Assert.Equal(package, name.Package);
        Assert.Equal(version, name.Version);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("Kestrel.Hana.3.zip", "isn't a .var")]
    [InlineData("Kestrel.Hana.var", "three parts")]
    [InlineData("Hana.var", "three parts")]
    [InlineData("Kestrel.Hana.3 (1).var", "isn't a whole number")]
    [InlineData("Kestrel.Hana.latest.var", "isn't a whole number")]
    [InlineData("Kestrel.Hana.-3.var", "isn't a whole number")]
    [InlineData("Kestrel.Hana.99999999999.var", "isn't a whole number")]
    [InlineData("Kestrel.Hana.Extra.3.var", "too many dots")]
    [InlineData("Kestrel.Hana.3.var.var", "too many dots")]
    [InlineData(".Hana.3.var", "creator is empty")]
    [InlineData("Kestrel..3.var", "package name is empty")]
    [InlineData(" Kestrel.Hana.3.var", "starts or ends with a space")]
    [InlineData("Kestrel.Hana.3", "isn't a .var")]
    public void Invalid_file_names_are_reported_not_thrown(string fileName, string reason)
    {
        Assert.False(PackageName.TryParseFileName(fileName, out var name, out var error));

        Assert.Null(name);
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Null_is_reported_not_thrown()
    {
        Assert.False(PackageName.TryParseFileName(null!, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Full_name_parses_without_extension()
    {
        Assert.True(PackageName.TryParseFullName("Kestrel.HairPack_02.7", out var name, out _));
        Assert.Equal("Kestrel.HairPack_02", name.PackageId);
        Assert.Equal("Kestrel.HairPack_02.7", name.FullName);
        Assert.Equal("Kestrel.HairPack_02.7.var", name.FileName);
    }

    [Fact]
    public void Identity_is_case_insensitive_and_original_case_is_kept()
    {
        PackageName.TryParseFileName("Kestrel.Hana.3.var", out var a, out _);
        PackageName.TryParseFileName("KESTREL.hana.3.var", out var b, out _);
        PackageName.TryParseFileName("Kestrel.Hana.4.var", out var c, out _);

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal("KESTREL.hana.3", b.FullName);
        Assert.NotEqual(a, c);
        Assert.True(a.IsSamePackage(c));
        Assert.Single(new HashSet<PackageName> { a, b });
    }

    [Fact]
    public void Names_sort_by_creator_package_then_version_number()
    {
        var names = new[] { "b.x.2", "A.x.10", "a.X.9", "a.y.1" }
            .Select(n => { PackageName.TryParseFullName(n, out var p, out _); return p; })
            .Order()
            .Select(p => p.FullName);

        Assert.Equal(["a.X.9", "A.x.10", "a.y.1", "b.x.2"], names);
    }

    [Fact]
    public void The_constructor_rejects_what_parsing_rejects()
    {
        Assert.Throws<ArgumentException>(() => new PackageName("a.b", "c", 1));
        Assert.Throws<ArgumentException>(() => new PackageName("", "c", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PackageName("a", "c", -1));
    }

    [Fact]
    public void Every_file_in_a_generated_library_parses_back_to_its_builder_name()
    {
        var info = FixtureLibrary.Generate(_temp.Path, 300);

        foreach (var file in info.Files)
        {
            Assert.True(PackageName.TryParseFileName(file, out var name, out var error), error);
            Assert.Equal(Path.GetFileNameWithoutExtension(file), name.FullName);
        }
    }
}
