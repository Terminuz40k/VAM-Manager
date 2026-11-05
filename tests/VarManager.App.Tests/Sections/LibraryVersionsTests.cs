using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

/// <summary>D14-1: one row per package, the newest installed version, unless every version is asked for.</summary>
public class LibraryVersionsTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly ListViewState _state = new();

    private LibrarySectionViewModel Create()
    {
        var vm = new LibrarySectionViewModel(_state, () => Addon);
        vm.Load(new PackageIndex(
        [
            Rec(Addon, "", "Kestrel.Hana.1.var", PackageLocation.AddonPackages),
            Rec(Addon, "Old", "kestrel.hana.3.var", PackageLocation.AddonPackages),
            Rec(Archive, "Kestrel", "Kestrel.Hana.5.var", PackageLocation.Archive),
            Rec(Archive, "Gale", "Gale.Bob.1.var", PackageLocation.Archive),
            Rec(Archive, "Gale", "Gale.Bob.2.var", PackageLocation.Archive),
            Rec(Addon, "", "Moss.Zed.1.var", PackageLocation.AddonPackages),
        ]));
        return vm;
    }

    private static string[] Names(LibrarySectionViewModel vm) => vm.Rows.Select(r => r.Record.FullName!).ToArray();

    [Fact]
    public void Each_package_is_one_row_its_newest_installed_version()
    {
        var vm = Create();

        Assert.Equal(["Gale.Bob.2", "kestrel.hana.3", "Moss.Zed.1"], Names(vm));
        Assert.Equal("3 packages", vm.Summary);
        var hana = vm.Rows.Single(r => r.Package == "hana");
        Assert.Equal("3 versions", hana.VersionsText);
        Assert.Equal([5, 1], hana.OtherVersions.Select(r => r.Version));
        Assert.Equal("", vm.Rows.Single(r => r.Package == "Zed").VersionsText);
    }

    [Fact]
    public void Showing_every_version_lists_each_file_and_is_remembered()
    {
        Create().AllVersions = true;

        Assert.True(_state.AllVersions);
        var again = Create();
        Assert.Equal(6, again.Rows.Count);
        Assert.Equal("6 packages", again.Summary);
    }

    [Fact]
    public void Filters_pick_from_the_versions_that_match()
    {
        var vm = Create();

        vm.ShowAddonPackages = false;

        // Only the archive copies are left, so Kestrel.Hana shows as its archived version 5.
        Assert.Equal(["Gale.Bob.2", "Kestrel.Hana.5"], Names(vm));
    }

    [Fact]
    public void Opening_an_older_version_selects_its_package_row()
    {
        var vm = Create();
        var oldest = vm.Rows.Single(r => r.Package == "hana").OtherVersions.Single(r => r.Version == 1);

        vm.Open(oldest.Record);

        Assert.Equal("kestrel.hana.3", Assert.Single(vm.Selection.SelectedItems).Record.FullName);
    }

    private static IndexRecord Rec(string root, string folder, string file, PackageLocation location)
    {
        var name = Path.GetFileNameWithoutExtension(file).Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(root, folder, file),
            Location = location,
            FullName = string.Join('.', name),
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
        };
    }
}
