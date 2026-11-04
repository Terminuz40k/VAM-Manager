using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>D7-2: tags in user.json.</summary>
public class UserTagTests : IDisposable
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
    public void A_tag_in_use_keeps_its_spelling_and_spaces_are_tidied()
    {
        var store = Store();
        store.AddTag(["A.One"], "  Short   hair ");
        store.AddTag(["A.Two", "A.One"], "short HAIR");

        Assert.Equal(["Short hair"], store.Tags("A.Two"));
        Assert.Equal(["Short hair"], store.Tags("A.One"));
        Assert.Equal([new TagCount("Short hair", 2)], Store().AllTags());
    }

    [Fact]
    public void Rename_changes_the_tag_on_every_package()
    {
        var store = Store();
        store.AddTag(["A.One", "A.Two"], "blond");
        store.AddTag(["A.One"], "tall");

        var changed = store.RenameTag("BLOND", "Blonde");

        Assert.Equal(2, changed);
        var reloaded = Store();
        Assert.Equal(["Blonde", "tall"], reloaded.Tags("A.One"));
        Assert.Equal(["Blonde"], reloaded.Tags("A.Two"));
    }

    [Fact]
    public void Renaming_onto_an_existing_tag_merges_them()
    {
        var store = Store();
        store.AddTag(["A.One"], "redhead");
        store.AddTag(["A.One", "A.Two"], "ginger");

        store.RenameTag("ginger", "Redhead");

        Assert.Equal(["redhead"], store.Tags("A.One"));
        Assert.Equal(["redhead"], store.Tags("A.Two"));
        Assert.Equal([new TagCount("redhead", 2)], store.AllTags());
    }

    [Fact]
    public void Delete_removes_the_tag_from_every_package_and_nothing_else()
    {
        var store = Store();
        store.AddTag(["A.One", "A.Two", "A.Three"], "wip");
        store.AddTag(["A.One"], "keep");
        store.SetRating(["A.Two"], 3);

        Assert.Equal(3, store.DeleteTag("WIP"));

        var reloaded = Store();
        Assert.Equal(["keep"], reloaded.Tags("A.One"));
        Assert.Equal(3, reloaded.Rating("A.Two"));
        // Nothing else was set on A.Three, so it is gone from the file.
        Assert.Equal(2, reloaded.LoadResult!.Value.Packages.Count);
    }

    [Fact]
    public void An_empty_tag_is_ignored()
    {
        var store = Store();

        store.AddTag(["A.One"], "   ");

        Assert.Empty(store.AllTags());
        Assert.Equal(0, store.RenameTag("x", " "));
    }
}
