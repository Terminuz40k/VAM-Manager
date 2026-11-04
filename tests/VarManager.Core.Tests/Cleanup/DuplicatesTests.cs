using VarManager.Core.Cleanup;
using VarManager.Core.Index;

namespace VarManager.Core.Tests.Cleanup;

/// <summary>D9-4: the same full name more than once in AddonPackages.</summary>
public class DuplicatesTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static IndexRecord Rec(string relative, long size = 1000, string? hash = null, PackageLocation location = PackageLocation.AddonPackages)
    {
        var fullName = Path.GetFileName(relative);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(location == PackageLocation.AddonPackages ? Addon : @"D:\Archive", relative + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = size,
            Sha256 = hash,
        };
    }

    [Fact]
    public void Shows_every_path_of_each_duplicate()
    {
        var index = new PackageIndex(
        [
            Rec(@"Looks\Kestrel\Kestrel.Hana.1", 500),
            Rec(@"Kestrel.Hana.1", 500),
            Rec(@"Old\Deep\Kestrel\kestrel.hana.1", 500),
            Rec(@"Gale.Bob.3"),
            Rec(@"Gale\Gale.Bob.3", location: PackageLocation.Archive),
        ]);

        var group = Assert.Single(new CleanupAnalyzer(index).Duplicates());

        Assert.Equal(
            [Path.Combine(Addon, "Kestrel.Hana.1.var"), Path.Combine(Addon, @"Looks\Kestrel\Kestrel.Hana.1.var"), Path.Combine(Addon, @"Old\Deep\Kestrel\kestrel.hana.1.var")],
            group.Copies.Select(c => c.Path));
        Assert.Equal(Path.Combine(Addon, "Kestrel.Hana.1.var"), group.Keep.Path);
        Assert.Equal(2, group.Extras.Count);
        Assert.Equal(1000, group.ExtraSize);
    }

    [Fact]
    public void Copies_are_known_identical_only_with_equal_hashes()
    {
        var same = new CleanupAnalyzer(new PackageIndex([Rec("A.B.1", hash: "aa"), Rec(@"x\A.B.1", hash: "AA")])).Duplicates().Single();
        var unknown = new CleanupAnalyzer(new PackageIndex([Rec("C.D.1", hash: "aa"), Rec(@"x\C.D.1")])).Duplicates().Single();
        var different = new CleanupAnalyzer(new PackageIndex([Rec("E.F.1", 10, "aa"), Rec(@"x\E.F.1", 11, "bb")])).Duplicates().Single();

        Assert.True(same.KnownIdentical);
        Assert.False(unknown.KnownIdentical);
        Assert.False(different.KnownIdentical);
    }

    [Fact]
    public void At_the_same_depth_the_copy_in_its_creator_folder_is_kept()
    {
        var index = new PackageIndex([Rec(@"DupTest\Kestrel.Hana.1"), Rec(@"Kestrel\Kestrel.Hana.1")]);

        Assert.Equal(Path.Combine(Addon, @"Kestrel\Kestrel.Hana.1.var"), new CleanupAnalyzer(index).Duplicates().Single().Keep.Path);
    }

    [Fact]
    public void Groups_that_free_the_most_space_come_first()
    {
        var index = new PackageIndex([Rec("Small.A.1", 10), Rec(@"x\Small.A.1", 10), Rec("Big.B.1", 900), Rec(@"x\Big.B.1", 900)]);

        Assert.Equal(["Big.B.1", "Small.A.1"], new CleanupAnalyzer(index).Duplicates().Select(d => d.FullName));
    }
}
