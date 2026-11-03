using VarManager.Core.Index;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

public class LibraryTotalsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;

    public LibraryTotalsTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void An_empty_index_has_zero_totals()
    {
        Assert.Equal(LibraryTotals.Empty, LibraryTotals.From(new PackageIndex()));
    }

    [Fact]
    public async Task Totals_match_the_index_after_every_refresh()
    {
        var service = new LibraryService(new IndexStore(_temp.Combine("VarManagerData")));
        var locations = new ScanLocations(_addon, _archive, null);
        new VarBuilder("A", "One", 1).Build(_addon);
        new VarBuilder("A", "Two", 1).AsBrokenZip().Build(Directory.CreateDirectory(Path.Combine(_addon, "sub")).FullName);
        new VarBuilder("Arch", "Pkg", 3).Build(Directory.CreateDirectory(Path.Combine(_archive, "Arch")).FullName);

        await service.RefreshAsync(locations);
        AssertMatchesDisk(LibraryTotals.From(service.Current), addonFiles: 2, archiveFiles: 1);

        File.Delete(Path.Combine(_addon, "A.One.1.var"));
        new VarBuilder("A", "Three", 2).AddFile("Custom/big.bin", new byte[50_000]).Build(_addon);
        await service.RefreshAsync(locations);
        AssertMatchesDisk(LibraryTotals.From(service.Current), addonFiles: 2, archiveFiles: 1);
    }

    private void AssertMatchesDisk(LibraryTotals totals, int addonFiles, int archiveFiles)
    {
        Assert.Equal(new LocationTotal(addonFiles, SizeOf(_addon)), totals.AddonPackages);
        Assert.Equal(new LocationTotal(archiveFiles, SizeOf(_archive)), totals.Archive);
    }

    private static long SizeOf(string folder) =>
        Directory.EnumerateFiles(folder, "*.var", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
}
