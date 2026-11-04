using VarManager.Core.Cleanup;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Cleanup;

/// <summary>D9-2: packages that aren't looks and that nothing installed or of your own uses.</summary>
public class UnusedTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static IndexRecord Rec(string fullName, long size = 1000, IndexContent? content = null, params string[] dependencies)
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
            Content = content,
            Dependencies = dependencies,
            AllDependencies = dependencies,
        };
    }

    private static readonly IndexContent Look = new() { AppearancePresets = 1 };

    private static LookVerdict Detect(IndexRecord r) => LookDetection.For(r);

    [Fact]
    public void Lists_size_and_reason_for_packages_nothing_uses()
    {
        var hair = Rec("Gale.Bob.3", 5000, new IndexContent { Hair = 2 });
        var index = new PackageIndex(
        [
            Rec("Kestrel.Hana.1", 9000, Look, "Gale.Bob.latest"),
            hair,
            Rec("Moss.Clothes.2", 3000, new IndexContent { Clothing = 3, Textures = 12 }),
            Rec("Moss.Empty.1", 100),
        ]);

        var unused = new CleanupAnalyzer(index).Unused(Detect);

        Assert.Equal(["Moss.Clothes.2", "Moss.Empty.1"], unused.Select(u => u.Record.FullName));
        Assert.Equal(3000, unused[0].Size);
        Assert.Equal("Not a look, and nothing installed or of your own uses it · holds 3 clothing items, 12 textures", unused[0].Reason);
        Assert.Equal("Not a look, and nothing installed or of your own uses it", unused[1].Reason);
    }

    [Fact]
    public void A_reference_from_your_own_scene_counts_as_used()
    {
        var index = new PackageIndex([Rec("Gale.Bob.3"), Rec("Moss.Tools.4")]);
        var own = new OwnContentIndex([new OwnContentFile { Path = @"C:\VaM\Saves\scene\a.json", References = ["Gale.Bob.min2"] }]);

        var unused = new CleanupAnalyzer(index, own).Unused(Detect);

        Assert.Equal(["Moss.Tools.4"], unused.Select(u => u.Record.FullName));
    }

    [Fact]
    public void Nested_references_count_and_only_the_version_a_reference_resolves_to_is_used()
    {
        var index = new PackageIndex(
        [
            Rec("Kestrel.Hana.1", content: Look, dependencies: []) with { AllDependencies = ["Gale.Bob.latest", "Moss.Skin.1"] },
            Rec("Gale.Bob.2"),
            Rec("Gale.Bob.3"),
            Rec("Moss.Skin.1"),
        ]);

        var unused = new CleanupAnalyzer(index).Unused(Detect);

        // "latest" picks version 3, so version 2 is unused; Moss.Skin is needed at depth 2.
        Assert.Equal(["Gale.Bob.2"], unused.Select(u => u.Record.FullName));
    }

    [Fact]
    public void Looks_by_override_unreadable_and_archive_only_packages_are_not_listed()
    {
        var marked = Rec("Moss.Marked.1");
        var index = new PackageIndex(
        [
            marked,
            Rec("Moss.Broken.1") with { Unreadable = true },
            Rec("Moss.Archived.1") with { Location = PackageLocation.Archive, Path = @"D:\Archive\Moss\Moss.Archived.1.var" },
        ]);

        var unused = new CleanupAnalyzer(index).Unused(r => LookHeuristic.Resolve(LookDetection.Facts(r), r == marked ? LookOverride.Look : LookOverride.None));

        Assert.Empty(unused);
    }

    [Fact]
    public void A_package_does_not_use_itself()
    {
        var index = new PackageIndex([Rec("Moss.Loop.1", dependencies: ["Moss.Loop.latest"])]);

        Assert.Single(new CleanupAnalyzer(index).Unused(Detect));
    }
}
