using VarManager.App.Sections;
using VarManager.Core.Index;

namespace VarManager.App.Tests.Sections;

/// <summary>D10-1: the Report screen.</summary>
public sealed class ReportSectionViewModelTests
{
    private static IndexRecord Rec(string path, PackageLocation location, long size, params string[] dependencies)
    {
        var fullName = Path.GetFileNameWithoutExtension(path);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = path, Location = location, FullName = fullName, Creator = name[0], Package = name[1],
            Version = int.Parse(name[2]), Size = size, Dependencies = dependencies, AllDependencies = dependencies,
        };
    }

    private readonly PackageIndex _index = new(
    [
        Rec(@"C:\VaM\AddonPackages\Kestrel.Hana.1.var", PackageLocation.AddonPackages, 2048, "Gale.Bob.3"),
        Rec(@"D:\Archive\Gale\Gale.Bob.3.var", PackageLocation.Archive, 1024),
    ]);

    [Fact]
    public async Task Restore_stages_the_archive_copies_through_D4_3()
    {
        IReadOnlyList<IndexRecord>? restored = null;
        var vm = new ReportSectionViewModel(() => (_index, r => LookDetection.For(r)), records =>
        {
            restored = records;
            return Task.FromResult("Staged 1 to restore");
        });
        await vm.LoadAsync();

        Assert.Equal("1 missing reference, needed by 1 installed package", vm.MissingText);
        Assert.Equal("Restore 1 from archive", vm.RestoreText);
        vm.RestoreCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(["Gale.Bob.3"], restored!.Select(r => r.FullName));
        Assert.Equal("Staged 1 to restore", vm.Notice);
    }

    [Fact]
    public async Task Shows_the_totals_and_opens_a_large_package_in_the_library()
    {
        IndexRecord? opened = null;
        string? navigated = null;
        var vm = new ReportSectionViewModel(() => (_index, r => LookDetection.For(r)), openInLibrary: r => opened = r);
        vm.NavigateRequested += (_, key) => navigated = key;
        await vm.LoadAsync();

        Assert.Equal("1", vm.AddonPackagesCount);
        Assert.Equal("1", vm.ArchiveCount);
        Assert.Equal(0, vm.LooksShare);
        vm.Largest.Single().OpenCommand!.Execute(null);

        Assert.Equal("Kestrel.Hana.1", opened!.FullName);
        Assert.Equal(LibrarySectionViewModel.SectionKey, navigated);
    }
}
