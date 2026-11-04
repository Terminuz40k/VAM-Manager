using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D7-3: collections from the list, grid and detail pane, the filter, and Settings.</summary>
public sealed class CollectionsTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-collections-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly LibrarySectionViewModel _library;

    public CollectionsTests()
    {
        _user = new UserStore(_data);
        _user.Load();
        _library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: _user);
        _library.Load(new PackageIndex(new[] { "Kestrel.Hana.1", "Velvet.Noor.1", "Gale.Bob.3" }.Select(Rec)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
            Directory.Delete(_data, recursive: true);
    }

    private static IndexRecord Rec(string fullName)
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
            Size = 1000,
        };
    }

    private PackageRowViewModel Row(string package) => _library.Rows.Single(r => r.Package == package);

    private void Select(params string[] packages)
    {
        _library.Selection.Clear();
        _library.Selection.Select(packages.Select(Row));
    }

    [Fact]
    public void A_package_can_be_in_several_collections()
    {
        Select("Hana", "Noor");
        _library.CollectionInput = "Keepers";
        _library.AddToCollectionCommand.Execute(null);
        Select("Hana");
        _library.CollectionInput = "To test";
        _library.AddToCollectionCommand.Execute(null);

        Assert.Equal(["Keepers", "To test"], Row("Hana").Collections);
        Assert.Equal(["Keepers"], Row("Noor").Collections);
        Assert.Equal("", _library.CollectionInput);
        Assert.Equal(["Keepers", "To test"], _library.SelectionCollections.Select(c => c.Text));
    }

    [Fact]
    public void The_context_menu_adds_the_selection_to_an_existing_collection()
    {
        _user.CreateCollection("Keepers");
        Select("Bob", "Noor");

        var item = Assert.Single(_library.AddToCollectionItems);
        item.Command.Execute(item.Parameter);

        Assert.Equal(["Keepers"], Row("Bob").Collections);
        Assert.Equal(["Keepers"], Row("Noor").Collections);
        Assert.True(_library.HasCollections);
    }

    [Fact]
    public void Removing_from_the_pane_takes_only_the_selection_out()
    {
        Select("Hana", "Noor");
        _library.AddToCollection("Keepers");
        Select("Hana");

        var chip = Assert.Single(_library.SelectionCollections);
        Assert.Equal("Remove from Keepers", chip.RemoveName);
        chip.RemoveCommand.Execute(chip.Tag);

        Assert.Empty(Row("Hana").Collections);
        Assert.Equal(["Keepers"], Row("Noor").Collections);
    }

    [Fact]
    public void Collection_filter()
    {
        Select("Hana", "Bob");
        _library.AddToCollection("Keepers");

        _library.CollectionFilter = _library.CollectionFilters.Single(o => o.Value == "Keepers");

        Assert.Equal(["Bob", "Hana"], _library.Rows.Select(r => r.Package));
        Assert.Equal("Collection: Keepers", Assert.Single(_library.Chips).Label);

        // Taking a package out while filtered drops it from the list at once.
        Select("Bob");
        _library.RemoveFromCollection("Keepers");
        Assert.Equal(["Hana"], _library.Rows.Select(r => r.Package));
    }

    [Fact]
    public void Collections_survive_a_restart_and_a_new_version()
    {
        Select("Hana");
        _library.AddToCollection("Keepers");

        var user = new UserStore(_data);
        user.Load();
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: user);
        library.Load(new PackageIndex([Rec("Kestrel.Hana.2")]));

        Assert.Equal(["Keepers"], library.Rows.Single().Collections);
    }

    [Fact]
    public void Settings_creates_renames_and_deletes_collections()
    {
        var confirm = true;
        var list = NameListViewModel.ForCollections(_user, _ => confirm);
        Assert.True(list.IsEmpty);

        list.NewName = "Later";
        list.CreateCommand.Execute(null);
        Assert.Equal("Created the collection \"Later\".", list.Status);
        Assert.Equal(["Later"], _library.AllCollections);

        Select("Noor");
        _library.AddToCollection("Later");
        var item = Assert.Single(list.Items);
        item.NewName = "Weekend";
        item.RenameCommand.Execute(null);
        Assert.Equal(["Weekend"], Row("Noor").Collections);

        confirm = false;
        list.Items.Single().DeleteCommand.Execute(null);
        Assert.Single(list.Items);

        confirm = true;
        list.Items.Single().DeleteCommand.Execute(null);
        Assert.True(list.IsEmpty);
        Assert.Empty(Row("Noor").Collections);
        Assert.Equal("Deleted the collection \"Weekend\".", list.Status);
    }
}
