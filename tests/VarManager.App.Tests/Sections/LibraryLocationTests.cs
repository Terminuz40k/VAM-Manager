using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class LibraryLocationTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const string Inbox = @"C:\Downloads";

    private readonly ListViewState _state = new();

    private LibrarySectionViewModel Create()
    {
        var vm = new LibrarySectionViewModel(_state, () => Addon);
        vm.Load(new PackageIndex(
        [
            Rec(Addon, "Looks", "AcidBubbles.Look.1.var", PackageLocation.AddonPackages),
            Rec(Archive, "AcidBubbles", "AcidBubbles.Look.1.var", PackageLocation.Archive),
            Rec(Archive, "Velvet", "Velvet.Noor.2.var", PackageLocation.Archive),
            Rec(Inbox, "", "Kestrel.New.1.var", PackageLocation.Inbox),
            Rec(Archive, "Kestrel", "Kestrel.New.1.var", PackageLocation.Archive),
            Rec(Addon, "", "Velvet.Clara.4.var", PackageLocation.AddonPackages),
            Rec(Addon, "Dupes", "Velvet.Clara.4.var", PackageLocation.AddonPackages),
        ]));
        return vm;
    }

    [Fact]
    public void A_package_in_several_places_is_one_row_listing_them_all()
    {
        var vm = Create();

        var look = Assert.Single(vm.Rows, r => r.Package == "Look");
        Assert.Equal("AddonPackages · Archive", look.LocationText);
        Assert.StartsWith(Addon, look.Path);
        Assert.Equal("Looks", look.Folder);
        Assert.True(look.IsInstalled);
    }

    [Fact]
    public void Archive_and_inbox_only_packages_show_once_with_the_archive_copy()
    {
        var vm = Create();

        var kestrel = Assert.Single(vm.Rows, r => r.Package == "New");
        Assert.Equal("Archive · Inbox", kestrel.LocationText);
        Assert.StartsWith(Archive, kestrel.Path);
        Assert.Equal("", kestrel.Folder);
        Assert.False(kestrel.IsInstalled);
        Assert.Equal("Archive", kestrel.NotInstalledText);
    }

    [Fact]
    public void Each_AddonPackages_copy_keeps_its_own_row()
    {
        var vm = Create();

        Assert.Equal(2, vm.Rows.Count(r => r.Package == "Clara"));
        Assert.Equal(5, vm.TotalCount);
    }

    [Fact]
    public void Unticking_archive_and_inbox_shows_only_what_is_installed()
    {
        var vm = Create();

        vm.ShowArchive = false;
        vm.ShowInbox = false;

        Assert.All(vm.Rows, r => Assert.True(r.IsInstalled));
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal("Location: AddonPackages", Assert.Single(vm.Chips).Label);
        Assert.Equal("Filters · 1", vm.FiltersButtonText);
        Assert.Equal(["Archive", "Inbox"], _state.HiddenLocations);
    }

    [Fact]
    public void A_row_shows_while_any_of_its_locations_is_ticked()
    {
        var vm = Create();

        vm.ShowAddonPackages = false;

        Assert.Contains(vm.Rows, r => r.Package == "Look");
        Assert.DoesNotContain(vm.Rows, r => r.Package == "Clara");
    }

    [Fact]
    public void The_location_chip_and_clear_filters_show_everything_again()
    {
        var vm = Create();
        vm.ShowArchive = false;

        vm.Chips[0].Remove.Execute(null);
        Assert.True(vm.ShowArchive);
        Assert.Equal(5, vm.Rows.Count);

        vm.ShowInbox = false;
        vm.ClearFiltersCommand.Execute(null);
        Assert.True(vm.ShowInbox);
        Assert.Null(_state.HiddenLocations);
    }

    [Fact]
    public void The_location_choice_is_remembered()
    {
        Create().ShowArchive = false;

        var reopened = Create();

        Assert.False(reopened.ShowArchive);
        Assert.DoesNotContain(reopened.Rows, r => r.Package == "Noor");
    }

    [Fact]
    public void Folder_choices_only_list_AddonPackages_folders()
    {
        var vm = Create();

        Assert.Equal([LibrarySectionViewModel.AnyFolder, "(root)", "Dupes", "Looks"], vm.FolderChoices);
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
