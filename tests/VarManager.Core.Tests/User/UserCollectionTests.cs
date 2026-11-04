using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>D7-3: collections in user.json.</summary>
public class UserCollectionTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private UserStore Store()
    {
        var store = new UserStore(_temp.Combine("VarManagerData"));
        store.Load();
        return store;
    }

    [Fact]
    public void A_package_can_be_in_several_collections()
    {
        var store = Store();
        store.AddToCollection(["A.One", "A.Two"], "Favourite looks");
        store.AddToCollection(["A.One"], "To test");

        var reloaded = Store();
        Assert.Equal(["Favourite looks", "To test"], reloaded.CollectionsOf("a.one"));
        Assert.Equal(["Favourite looks"], reloaded.CollectionsOf("A.Two"));
        Assert.Equal([new CollectionCount("Favourite looks", 2), new CollectionCount("To test", 1)], reloaded.AllCollections());
        Assert.Equal(["Favourite looks", "To test"], reloaded.CollectionsByPackage()["A.ONE"]);
    }

    [Fact]
    public void A_collection_can_be_created_empty_and_only_once()
    {
        var store = Store();

        Assert.True(store.CreateCollection(" Later "));
        Assert.False(store.CreateCollection("later"));

        Assert.Equal([new CollectionCount("Later", 0)], Store().AllCollections());
    }

    [Fact]
    public void Adding_to_a_collection_by_another_case_uses_the_existing_one()
    {
        var store = Store();
        store.AddToCollection(["A.One"], "Keepers");
        store.AddToCollection(["A.Two", "A.One"], "KEEPERS");

        Assert.Equal([new CollectionCount("Keepers", 2)], store.AllCollections());
    }

    [Fact]
    public void Removing_takes_packages_out_and_keeps_the_collection()
    {
        var store = Store();
        store.AddToCollection(["A.One", "A.Two"], "Keepers");

        store.RemoveFromCollection(["A.One"], "keepers");

        Assert.Empty(store.CollectionsOf("A.One"));
        Assert.Equal([new CollectionCount("Keepers", 1)], Store().AllCollections());
    }

    [Fact]
    public void Rename_and_merge()
    {
        var store = Store();
        store.AddToCollection(["A.One"], "Old");
        store.AddToCollection(["A.One", "A.Two"], "Best");

        Assert.Equal(1, store.RenameCollection("Old", "Older"));
        Assert.Equal(["Best", "Older"], store.CollectionsOf("A.One"));

        store.RenameCollection("Older", "best");
        Assert.Equal([new CollectionCount("Best", 2)], Store().AllCollections());
    }

    [Fact]
    public void Deleting_a_collection_leaves_the_packages_other_data_alone()
    {
        var store = Store();
        store.AddToCollection(["A.One", "A.Two"], "Gone");
        store.SetRating(["A.One"], 4);
        var changed = new List<IReadOnlyCollection<string>>();
        store.Changed += (_, ids) => changed.Add(ids);

        Assert.Equal(2, store.DeleteCollection("gone"));

        Assert.Empty(Store().AllCollections());
        Assert.Equal(4, Store().Rating("A.One"));
        Assert.Equal(["A.One", "A.Two"], Assert.Single(changed));
    }

    [Fact]
    public void Changes_that_change_nothing_are_not_saved_or_reported()
    {
        var store = Store();
        store.AddToCollection(["A.One"], "Keepers");
        var changed = 0;
        store.Changed += (_, _) => changed++;

        store.AddToCollection(["A.One"], "Keepers");
        store.RemoveFromCollection(["A.Two"], "Keepers");
        store.RenameCollection("Missing", "Other");

        Assert.Equal(0, changed);
    }
}
