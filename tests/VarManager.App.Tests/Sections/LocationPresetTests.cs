using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

/// <summary>R1-7: one-click Installed / Archived / All location presets.</summary>
public sealed class LocationPresetTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const string Inbox = @"D:\Downloads";

    private static IndexRecord Rec(string root, PackageLocation location, string fullName)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(root, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
        };
    }

    private static (LibrarySectionViewModel Library, ListViewState State) Library()
    {
        var state = new ListViewState();
        var library = new LibrarySectionViewModel(state, () => Addon);
        library.Load(new PackageIndex(
        [
            Rec(Addon, PackageLocation.AddonPackages, "Kestrel.Hana.1"),
            Rec(Archive, PackageLocation.Archive, "Moss.Grove.1"),
            Rec(Inbox, PackageLocation.Inbox, "Wren.Shoes.1"),
        ]));
        return (library, state);
    }

    [Fact]
    public void Each_preset_shows_one_location_and_All_shows_every_one()
    {
        var (library, state) = Library();
        Assert.True(library.ShowAllLocations);
        Assert.False(library.ShowInstalledOnly);

        library.ShowInstalledOnly = true;
        Assert.Equal(["Hana"], library.Rows.Select(r => r.Package));
        Assert.True(library.ShowInstalledOnly);
        Assert.False(library.ShowAllLocations);
        Assert.False(library.ShowArchive);

        library.ShowArchivedOnly = true;
        Assert.Equal(["Grove"], library.Rows.Select(r => r.Package));
        Assert.False(library.ShowInstalledOnly);
        Assert.True(library.ShowArchivedOnly);

        library.ShowAllLocations = true;
        Assert.Equal(3, library.Rows.Count);
        Assert.Null(state.HiddenLocations);
    }

    [Fact]
    public void Unpressing_a_preset_keeps_it_and_a_custom_choice_presses_none()
    {
        var (library, _) = Library();
        library.ShowArchivedOnly = true;

        library.ShowArchivedOnly = false;
        Assert.True(library.ShowArchivedOnly);

        library.ShowAddonPackages = true; // AddonPackages and the archive, from the Filters panel
        Assert.False(library.ShowArchivedOnly);
        Assert.False(library.ShowInstalledOnly);
        Assert.False(library.ShowAllLocations);
        Assert.Equal(["Grove", "Hana"], library.Rows.Select(r => r.Package).Order());
    }
}
