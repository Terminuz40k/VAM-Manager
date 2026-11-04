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
            [Path.Combine(Addon, @"Old\Deep\Kestrel\kestrel.hana.1.var"), Path.Combine(Addon, @"Looks\Kestrel\Kestrel.Hana.1.var"), Path.Combine(Addon, "Kestrel.Hana.1.var")],
            group.Copies.Select(c => c.Path));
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
    public void The_copy_in_the_deepest_folder_is_kept_because_new_downloads_land_at_the_top()
    {
        var index = new PackageIndex([Rec(@"Kestrel.Hana.1"), Rec(@"Looks\Kestrel\Kestrel.Hana.1"), Rec(@"Looks\Kestrel.Hana.1")]);

        var group = new CleanupAnalyzer(index).Duplicates().Single();

        Assert.False(group.NeedsChoice);
        Assert.Equal(Path.Combine(Addon, @"Looks\Kestrel\Kestrel.Hana.1.var"), group.Keep!.Path);
        Assert.Equal([Path.Combine(Addon, @"Looks\Kestrel.Hana.1.var"), Path.Combine(Addon, "Kestrel.Hana.1.var")], group.Extras.Select(e => e.Path));
    }

    [Fact]
    public void A_tie_at_the_deepest_folder_waits_for_you_to_pick_and_comes_first()
    {
        var index = new PackageIndex(
        [
            Rec(@"Big.B.1", 900), Rec(@"x\Big.B.1", 900),
            Rec(@"Kestrel\Kestrel.Hana.1"), Rec(@"Looks\Kestrel.Hana.1"), Rec(@"Kestrel.Hana.1"),
        ]);

        var groups = new CleanupAnalyzer(index).Duplicates();

        var tied = groups[0];
        Assert.Equal("Kestrel.Hana.1", tied.FullName);
        Assert.True(tied.NeedsChoice);
        Assert.Null(tied.Keep);
        Assert.Empty(tied.Extras);
        Assert.Equal(0, tied.ExtraSize);
        Assert.False(groups[1].NeedsChoice);
    }

    [Fact]
    public void Picking_a_copy_keeps_it_and_makes_the_others_the_extras()
    {
        var index = new PackageIndex([Rec(@"Kestrel\Kestrel.Hana.1", 10), Rec(@"Looks\Kestrel.Hana.1", 20), Rec(@"Kestrel.Hana.1", 30)]);
        var tied = new CleanupAnalyzer(index).Duplicates().Single();

        var picked = tied.WithKeep(tied.Copies[1]);

        Assert.False(picked.NeedsChoice);
        Assert.Equal(Path.Combine(Addon, @"Looks\Kestrel.Hana.1.var"), picked.Keep!.Path);
        Assert.Equal(40, picked.ExtraSize);
        Assert.Throws<ArgumentException>(() => picked.WithKeep(Rec(@"Elsewhere\Kestrel.Hana.1")));
    }

    [Fact]
    public void Groups_that_free_the_most_space_come_first()
    {
        var index = new PackageIndex([Rec("Small.A.1", 10), Rec(@"x\Small.A.1", 10), Rec("Big.B.1", 900), Rec(@"x\Big.B.1", 900)]);

        Assert.Equal(["Big.B.1", "Small.A.1"], new CleanupAnalyzer(index).Duplicates().Select(d => d.FullName));
    }
}
