using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

/// <summary>R1-14: Keep, Move back and Move all kept back pass the right packages to the app.</summary>
public sealed class KeepActionsTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const string Keep = @"D:\VaM Keep";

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

    private readonly List<string> _kept = [];
    private readonly List<(string? Group, string[] Names)> _movedBack = [];

    private LibrarySectionViewModel Library()
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon)
        {
            KeepStager = records =>
            {
                _kept.AddRange(records.Select(r => r.FullName!));
                return Task.FromResult("Staged to keep");
            },
            MoveBackStager = (records, group) =>
            {
                _movedBack.Add((group, records.Select(r => r.FullName!).ToArray()));
                return Task.FromResult("Staged to move back");
            },
        };
        library.Load(new PackageIndex(
        [
            Rec(Addon, PackageLocation.AddonPackages, "Kestrel.Hana.1"),
            Rec(Archive, PackageLocation.Archive, "Moss.Grove.1"),
            Rec(Keep, PackageLocation.Keep, "Velvet.Noor.1"),
            Rec(Archive, PackageLocation.Archive, "Velvet.Noor.1"),
            Rec(Keep, PackageLocation.Keep, "Wren.Mia.1"),
        ]));
        return library;
    }

    [Fact]
    public async Task Keep_takes_installed_and_archived_packages_but_not_kept_ones()
    {
        var library = Library();
        library.ShowKept = true;
        library.Selection.Select(library.Rows);

        Assert.Equal("Keep 2", library.KeepButtonText);
        Assert.Equal("Move 2 back to AddonPackages", library.MoveBackButtonText);
        await library.KeepSelectedAsync();

        Assert.Equal(["Kestrel.Hana.1", "Moss.Grove.1"], _kept.Order());
        Assert.Equal("Staged to keep", library.Notice);
    }

    [Fact]
    public async Task Move_back_takes_the_selected_kept_packages_and_Move_all_every_one()
    {
        var library = Library();
        library.ShowKeptOnly = true;
        library.Selection.Select(library.Rows.Where(r => r.Package == "Noor"));

        await library.MoveBackSelectedAsync();
        library.ShowAddonPackages = true;
        library.ShowKept = false; // Move all doesn't depend on what is shown
        await library.MoveAllKeptBackAsync();

        Assert.Null(_movedBack[0].Group);
        Assert.Equal(["Velvet.Noor.1"], _movedBack[0].Names);
        Assert.Equal("Move kept packages back to AddonPackages (2)", _movedBack[1].Group);
        Assert.Equal(["Velvet.Noor.1", "Wren.Mia.1"], _movedBack[1].Names.Order());
    }
}

/// <summary>R1-14: Pending shows Keep and To be deleted paths short, like AddonPackages and Archive.</summary>
public sealed class PendingShortPathTests
{
    [Fact]
    public void Keep_and_To_be_deleted_paths_are_shortened()
    {
        var locations = new VarManager.Core.Pending.QueueLocations(@"C:\VaM\AddonPackages", @"D:\Archive", null, @"D:\VaM Keep", @"D:\Trash");

        Assert.Equal(@"Keep\Looks\A.B.1.var", PendingSectionViewModel.ShortPath(@"D:\VaM Keep\Looks\A.B.1.var", locations));
        Assert.Equal(@"To be deleted\A.B.1.var", PendingSectionViewModel.ShortPath(@"D:\Trash\A.B.1.var", locations));
        Assert.Equal(@"E:\Other\A.B.1.var", PendingSectionViewModel.ShortPath(@"E:\Other\A.B.1.var", locations));
    }
}
