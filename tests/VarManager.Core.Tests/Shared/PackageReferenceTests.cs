using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

public class PackageReferenceTests
{
    // ---- parsing ----

    [Theory]
    [InlineData("Kestrel.HairPack_02.7", "Kestrel", "HairPack_02", ReferenceKind.Exact, 7, "Kestrel.HairPack_02.7")]
    [InlineData("Moonward.SkinTextures.latest", "Moonward", "SkinTextures", ReferenceKind.Latest, 0, "Moonward.SkinTextures.latest")]
    [InlineData("Saltmarsh.Morphs.min12", "Saltmarsh", "Morphs", ReferenceKind.Minimum, 12, "Saltmarsh.Morphs.min12")]
    [InlineData("a.b.LATEST", "a", "b", ReferenceKind.Latest, 0, "a.b.latest")]
    [InlineData("a.b.Min3", "a", "b", ReferenceKind.Minimum, 3, "a.b.min3")]
    [InlineData("  a.b.0  ", "a", "b", ReferenceKind.Exact, 0, "a.b.0")]
    [InlineData("Some Creator.Pack Name.2", "Some Creator", "Pack Name", ReferenceKind.Exact, 2, "Some Creator.Pack Name.2")]
    public void Valid_references_parse(string text, string creator, string package, ReferenceKind kind, int version, string canonical)
    {
        Assert.True(PackageReference.TryParse(text, out var r, out var error), error);

        Assert.Equal(creator, r.Creator);
        Assert.Equal(package, r.Package);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(version, r.Version);
        Assert.Equal(canonical, r.ToString());
        Assert.Equal($"{creator}.{package}", r.PackageId);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("Kestrel", "isn't a package reference")]
    [InlineData("Kestrel.", "isn't a package reference")]
    [InlineData("Kestrel.Hana", "isn't a version")]
    [InlineData("Kestrel.Hana.newest", "isn't a version")]
    [InlineData("Kestrel.Hana.min", "isn't a version")]
    [InlineData("Kestrel.Hana.min-2", "isn't a version")]
    [InlineData("Kestrel.Hana.Extra.3", "too many dots")]
    [InlineData(".Hana.3", "creator is empty")]
    public void Invalid_references_are_reported_not_thrown(string text, string reason)
    {
        Assert.False(PackageReference.TryParse(text, out var r, out var error));

        Assert.Null(r);
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Equality_ignores_case_but_not_kind_or_version()
    {
        Parse("Kestrel.Hana.3", out var a);
        Parse("kestrel.HANA.3", out var b);
        Parse("Kestrel.Hana.min3", out var c);
        Parse("Kestrel.Hana.latest", out var d);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        Assert.NotEqual(c, d);
    }

    // ---- resolving against versions ----

    public static TheoryData<string, int[], int?> Resolutions => new()
    {
        // exact
        { "C.P.3", [1, 2, 3, 4], 3 },
        { "C.P.3", [1, 2, 4], null },
        { "C.P.3", [], null },
        { "C.P.0", [0], 0 },
        // latest
        { "C.P.latest", [1, 7, 3], 7 },
        { "C.P.latest", [5], 5 },
        { "C.P.latest", [], null },
        // minN: the newest version that is N or higher
        { "C.P.min3", [1, 2, 3], 3 },
        { "C.P.min3", [1, 4, 9, 2], 9 },
        { "C.P.min3", [1, 2], null },
        { "C.P.min3", [], null },
        { "C.P.min0", [0], 0 },
        // order and duplicates don't matter
        { "C.P.latest", [9, 9, 2, 10, 1], 10 },
        { "C.P.min10", [9, 10, 10, 11], 11 },
    };

    [Theory]
    [MemberData(nameof(Resolutions))]
    public void Resolves_against_available_versions(string text, int[] available, int? expected)
    {
        Parse(text, out var r);

        var found = r.TryResolve(available, out var version);

        Assert.Equal(expected.HasValue, found);
        if (expected.HasValue)
            Assert.Equal(expected.Value, version);
    }

    // ---- resolving against package names ----

    [Theory]
    [InlineData("Kestrel.Hana.3", "Kestrel.Hana.3")]
    [InlineData("kestrel.hana.latest", "Kestrel.Hana.4")]
    [InlineData("Kestrel.Hana.min2", "Kestrel.Hana.4")]
    [InlineData("Kestrel.Hana.min5", null)]
    [InlineData("Kestrel.Hana.2", null)]
    [InlineData("Kestrel.Other.latest", null)]
    [InlineData("Velvetbox.Hana.latest", null)]
    public void Resolves_against_package_names_and_ignores_other_packages(string text, string? expected)
    {
        var installed = new[] { "Kestrel.Hana.1", "Kestrel.Hana.3", "Kestrel.Hana.4", "Kestrel.Hanami.9", "Velvetbox.Noor.2" }
            .Select(n => { PackageName.TryParseFullName(n, out var p, out _); return p; });
        Parse(text, out var r);

        var found = r.TryResolve(installed, out var resolved);

        Assert.Equal(expected is not null, found);
        Assert.Equal(expected, resolved?.FullName);
    }

    [Theory]
    [InlineData("Kestrel.Hana.3", "Kestrel.Hana.3", true)]
    [InlineData("Kestrel.Hana.3", "Kestrel.Hana.4", false)]
    [InlineData("Kestrel.Hana.min3", "kestrel.hana.4", true)]
    [InlineData("Kestrel.Hana.min3", "Kestrel.Hana.2", false)]
    [InlineData("Kestrel.Hana.latest", "Kestrel.Hana.1", true)]
    [InlineData("Kestrel.Hana.latest", "Kestrel.Other.1", false)]
    public void IsSatisfiedBy_matches_package_and_version_rule(string text, string candidate, bool expected)
    {
        Parse(text, out var r);
        PackageName.TryParseFullName(candidate, out var name, out _);

        Assert.Equal(expected, r.IsSatisfiedBy(name));
    }

    private static void Parse(string text, out PackageReference r) =>
        Assert.True(PackageReference.TryParse(text, out r, out var error), error);
}
