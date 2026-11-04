using VarManager.Core.Index;

namespace VarManager.Core.Tests.Index;

/// <summary>D10-1: the Report numbers, straight from the index.</summary>
public class LibraryReportTests
{
    private static IndexRecord Rec(string path, PackageLocation location, long size, IndexContent? content = null, params string[] dependencies)
    {
        var fullName = Path.GetFileNameWithoutExtension(path);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = path,
            Location = location,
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

    private static PackageIndex Index() => new(
    [
        Rec(@"C:\VaM\AddonPackages\Kestrel.Hana.1.var", PackageLocation.AddonPackages, 9000, Look, "Gale.Bob.3", "Moss.Gone.1"),
        Rec(@"C:\VaM\AddonPackages\Velvet.Noor.1.var", PackageLocation.AddonPackages, 7000, Look, "Gale.Bob.3"),
        Rec(@"C:\VaM\AddonPackages\Moss.Tools.2.var", PackageLocation.AddonPackages, 500),
        Rec(@"C:\VaM\AddonPackages\Moss.Broken.1.var", PackageLocation.AddonPackages, 50) with { Unreadable = true },
        Rec(@"D:\Archive\Kestrel\Kestrel.Hana.1.var", PackageLocation.Archive, 9000),
        Rec(@"D:\Archive\Gale\Gale.Bob.3.var", PackageLocation.Archive, 3000),
        Rec(@"D:\Archive\Gale\_reuploads\2026-10-01\Gale.Bob.3.var", PackageLocation.Archive, 3100),
        Rec(@"D:\Inbox\New.Thing.1.var", PackageLocation.Inbox, 400),
    ]);

    [Fact]
    public void Numbers_match_the_index()
    {
        var index = Index();

        var report = LibraryReport.From(index, r => LookDetection.For(r));

        Assert.Equal(new LocationTotal(4, 16550), report.Totals.AddonPackages);
        Assert.Equal(new LocationTotal(3, 15100), report.Totals.Archive);
        Assert.Equal(LibraryTotals.From(index), report.Totals);
        Assert.Equal(new LocationTotal(1, 400), report.Inbox);
        Assert.Equal(new LocationTotal(2, 16000), report.Looks);
        Assert.Equal(new LocationTotal(2, 550), report.Other);
        Assert.Equal(report.Totals.AddonPackages.Size, report.Looks.Size + report.Other.Size);
        Assert.Equal(1, report.Unreadable);
        Assert.Equal(2, report.ArchivedPackages);
        Assert.Equal(1, report.ArchiveOnly);
    }

    [Fact]
    public void Largest_installed_packages_come_first()
    {
        var report = LibraryReport.From(Index(), r => LookDetection.For(r), largest: 2);

        Assert.Equal(["Kestrel.Hana.1", "Velvet.Noor.1"], report.Largest.Select(r => r.FullName));
    }

    [Fact]
    public void Missing_dependencies_and_the_archive_copies_that_fill_them()
    {
        var report = LibraryReport.From(Index(), r => LookDetection.For(r));

        Assert.Equal(2, report.MissingReferences);
        Assert.Equal(2, report.PackagesWithMissing);
        var copy = Assert.Single(report.RestorableFromArchive);
        Assert.Equal("Gale.Bob.3", copy.FullName);
        Assert.Equal(PackageLocation.Archive, copy.Location);
    }
}
