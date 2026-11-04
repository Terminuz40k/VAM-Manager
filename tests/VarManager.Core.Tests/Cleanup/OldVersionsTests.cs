using VarManager.Core.Cleanup;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;

namespace VarManager.Core.Tests.Cleanup;

/// <summary>D9-3: lower versions of a package that nothing pins exactly.</summary>
public class OldVersionsTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static IndexRecord Rec(string fullName, long size = 1000, params string[] dependencies)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, fullName + ".var"),
            Location = PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = size,
            Dependencies = dependencies,
            AllDependencies = dependencies,
        };
    }

    [Fact]
    public void Lower_versions_are_listed_and_the_newest_never()
    {
        var index = new PackageIndex([Rec("Gale.Bob.1", 100), Rec("Gale.Bob.2", 200), Rec("Gale.Bob.3", 300), Rec("Moss.Only.4")]);

        var old = new CleanupAnalyzer(index).OldVersions();

        Assert.Equal(["Gale.Bob.2", "Gale.Bob.1"], old.Select(o => o.Record.FullName));
        Assert.Equal("Version 2 · version 3 is installed and nothing references version 2 exactly", old[0].Reason);
    }

    [Fact]
    public void A_version_pinned_by_an_exact_reference_is_never_listed()
    {
        var index = new PackageIndex(
        [
            Rec("Gale.Bob.1"), Rec("Gale.Bob.2"), Rec("Gale.Bob.3"),
            Rec("Kestrel.Hana.1", 1000, "gale.bob.1"),
        ]);
        var own = new OwnContentIndex([new OwnContentFile { Path = @"C:\VaM\Saves\scene\a.json", References = ["Gale.Bob.2"] }]);

        Assert.Empty(new CleanupAnalyzer(index, own).OldVersions());
    }

    [Fact]
    public void Latest_and_minN_references_do_not_keep_an_old_version()
    {
        var index = new PackageIndex([Rec("Gale.Bob.2"), Rec("Gale.Bob.3"), Rec("Kestrel.Hana.1", 1000, "Gale.Bob.latest", "Gale.Bob.min2")]);

        Assert.Equal(["Gale.Bob.2"], new CleanupAnalyzer(index).OldVersions().Select(o => o.Record.FullName));
    }

    [Fact]
    public void Archived_versions_do_not_make_an_installed_one_old()
    {
        var archived = Rec("Gale.Bob.5") with { Location = PackageLocation.Archive, Path = @"D:\Archive\Gale\Gale.Bob.5.var" };
        var index = new PackageIndex([Rec("Gale.Bob.3"), archived]);

        Assert.Empty(new CleanupAnalyzer(index).OldVersions());
    }
}
