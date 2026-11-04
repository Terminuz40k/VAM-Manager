using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D7-2: tags on packages, the tag filter, and renaming and deleting tags in Settings.</summary>
public sealed class TagsTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-tags-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly LibrarySectionViewModel _library;
    private bool _confirm = true;

    public TagsTests()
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

    private void Tag(string tag, params string[] packages)
    {
        Select(packages);
        _library.TagInput = tag;
        _library.AddTagCommand.Execute(null);
    }

    [Fact]
    public void A_typed_tag_goes_on_every_selected_package_and_the_box_empties()
    {
        Tag("blonde", "Hana", "Noor");

        Assert.Equal(["blonde"], Row("Hana").Tags);
        Assert.Equal(["blonde"], Row("Noor").Tags);
        Assert.Empty(Row("Bob").Tags);
        Assert.Equal("", _library.TagInput);
        Assert.Equal(["blonde"], _library.AllTags);
    }

    [Fact]
    public void The_pane_shows_how_many_of_the_selection_have_each_tag()
    {
        Tag("blonde", "Hana", "Noor");
        Tag("tall", "Hana");

        Select("Hana", "Noor");

        Assert.Equal(["blonde", "tall · 1 of 2"], _library.SelectionTags.Select(t => t.Text));
    }

    [Fact]
    public void Removing_a_tag_from_the_pane_takes_it_off_the_selection_only()
    {
        Tag("blonde", "Hana", "Noor");
        Select("Hana");

        _library.SelectionTags.Single().RemoveCommand.Execute("blonde");

        Assert.Empty(Row("Hana").Tags);
        Assert.Equal(["blonde"], Row("Noor").Tags);
        Assert.Empty(_library.SelectionTags);
    }

    [Fact]
    public void The_tag_filter_shows_tagged_packages_and_clears_when_the_tag_is_deleted()
    {
        Tag("blonde", "Hana");
        Tag("tall", "Noor");

        _library.TagFilter = _library.TagFilters.Single(o => o.Value == "tall");
        Assert.Equal(["Noor"], _library.Rows.Select(r => r.Package));
        Assert.Equal("Tag: tall", Assert.Single(_library.Chips).Label);

        NameListViewModel.ForTags(_user, _ => true).Delete(NameListViewModel.ForTags(_user, _ => true).Items.Single(i => i.Name == "tall"));

        Assert.Equal(NameFilterOption.Any, _library.TagFilter);
        Assert.Equal(3, _library.Rows.Count);
        Assert.Empty(_library.Chips);
    }

    [Fact]
    public void Settings_renames_a_tag_across_all_packages()
    {
        Tag("blond", "Hana", "Noor");
        var tags = NameListViewModel.ForTags(_user, _ => _confirm);
        var item = Assert.Single(tags.Items);
        Assert.Equal("2 packages", item.CountText);

        item.NewName = "blonde";
        item.RenameCommand.Execute(null);

        Assert.Equal(["blonde"], Row("Hana").Tags);
        Assert.Equal(["blonde"], Row("Noor").Tags);
        Assert.Equal("Renamed \"blond\" to \"blonde\" on 2 packages.", tags.Status);
        Assert.Equal("blonde", Assert.Single(tags.Items).Name);
    }

    [Fact]
    public void Settings_deletes_a_tag_across_all_packages_only_when_confirmed()
    {
        Tag("wip", "Hana", "Noor", "Bob");
        var tags = NameListViewModel.ForTags(_user, _ => _confirm);

        _confirm = false;
        tags.Items.Single().DeleteCommand.Execute(null);
        Assert.Equal(["wip"], Row("Bob").Tags);

        _confirm = true;
        tags.Items.Single().DeleteCommand.Execute(null);
        Assert.All(_library.Rows, r => Assert.Empty(r.Tags));
        Assert.True(tags.IsEmpty);
        Assert.Equal("Removed \"wip\" from 3 packages.", tags.Status);
    }
}
