using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class LibraryDetailTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly ListViewState _state = new();

    private LibrarySectionViewModel Create()
    {
        var vm = new LibrarySectionViewModel(_state, () => Addon, _ => { }, _ => { });
        vm.Load(new PackageIndex(
        [
            Rec(Addon, "Scene.Main.1", deps: ["Velvet.Noor.latest", "Gone.Pkg.1", "Kept.Away.2"], all: ["Velvet.Noor.latest", "Gone.Pkg.1", "Kept.Away.2", "Deep.Lost.3"],
                content: new IndexContent { Scenes = [new IndexScene("Saves/scene/a.json", 2)], AppearancePresets = 1, Hair = 3 }),
            Rec(Addon, "Velvet.Noor.2", description: "  A look  ", license: "CC BY"),
            Rec(Addon, "Other.User.1", deps: ["Velvet.Noor.2"], all: ["Velvet.Noor.2"]),
            Rec(Archive, "Kept.Away.2", location: PackageLocation.Archive),
        ]));
        return vm;
    }

    private static PackageRowViewModel Row(LibrarySectionViewModel vm, string package) => vm.Rows.Single(r => r.Package == package);

    private static PackageDetailViewModel SelectOne(LibrarySectionViewModel vm, string package)
    {
        vm.Selection.Click(Row(vm, package), ctrl: false, shift: false);
        return Assert.IsType<PackageDetailViewModel>(vm.Detail);
    }

    [Fact]
    public void Nothing_selected_shows_the_placeholder()
    {
        var vm = Create();

        Assert.Null(vm.Detail);
        Assert.False(vm.HasDetail);
    }

    [Fact]
    public void One_package_shows_its_metadata_and_contents()
    {
        var vm = Create();

        var detail = SelectOne(vm, "Main");

        Assert.Equal("Scene.Main.1", detail.Title);
        Assert.StartsWith("v1 · ", detail.Subtitle);
        Assert.Equal("AddonPackages", detail.LocationText);
        Assert.Equal("1 scene (2 people) · 1 look · 3 hair", detail.Contents);
        Assert.True(vm.HasDetail);

        var noor = SelectOne(vm, "Noor");
        Assert.Equal("A look", noor.Description);
        Assert.Equal("CC BY", noor.License);
    }

    [Fact]
    public void Dependencies_show_installed_elsewhere_and_missing()
    {
        var detail = SelectOne(Create(), "Main");

        Assert.Equal(
            [("Velvet.Noor.latest", "Installed"), ("Gone.Pkg.1", "Missing"), ("Kept.Away.2", "In archive")],
            detail.Dependencies.Select(d => (d.Name, d.Status)));
        Assert.False(detail.Dependencies[1].CanOpen);
        Assert.Equal(["Deep.Lost.3"], detail.IndirectMissing.Select(d => d.Name));
        Assert.Equal("Dependencies · 3, 3 missing", detail.DependenciesHeader);
    }

    [Fact]
    public void Used_by_lists_the_installed_packages_that_need_it()
    {
        var vm = Create();

        var detail = SelectOne(vm, "Noor");

        Assert.Equal(["Other.User.1", "Scene.Main.1"], detail.UsedBy.Select(u => u.Name));
        Assert.Equal("Used by · 2", detail.UsedByHeader);
        Assert.Equal("Used by · nothing installed", SelectOne(vm, "User").UsedByHeader);
    }

    [Fact]
    public void Clicking_a_dependency_opens_it_and_clears_what_hides_it()
    {
        var vm = Create();
        vm.SearchText = "main";
        vm.ShowArchive = false;
        var detail = SelectOne(vm, "Main");
        PackageRowViewModel? revealed = null;
        vm.RevealRequested += (_, row) => revealed = row;

        detail.Dependencies.Single(d => d.Name == "Kept.Away.2").OpenCommand!.Execute(null);

        Assert.Equal("", vm.SearchText);
        Assert.True(vm.ShowArchive);
        Assert.Equal("Away", Assert.Single(vm.Selection.SelectedItems).Package);
        Assert.Equal("Away", revealed!.Package);
        Assert.Equal("Kept.Away.2", Assert.IsType<PackageDetailViewModel>(vm.Detail).Title);
    }

    [Fact]
    public void Clicking_a_used_by_entry_opens_it_and_keeps_a_search_that_already_shows_it()
    {
        var vm = Create();
        vm.SearchText = "e";
        var detail = SelectOne(vm, "Noor");

        detail.UsedBy.Single(u => u.Name == "Other.User.1").OpenCommand!.Execute(null);

        Assert.Equal("e", vm.SearchText);
        Assert.Equal("User", Assert.Single(vm.Selection.SelectedItems).Package);
    }

    [Fact]
    public void Several_packages_show_count_size_and_shared_actions()
    {
        var vm = Create();

        vm.Selection.SelectAll();

        var detail = Assert.IsType<SelectionDetailViewModel>(vm.Detail);
        Assert.Equal("4 packages selected", detail.Title);
        Assert.Equal(Formatting.Bytes(4 * 1000), detail.SizeText);
    }

    [Fact]
    public void Typing_a_search_keeps_the_pane_for_the_same_package()
    {
        var vm = Create();
        var detail = SelectOne(vm, "Main");

        vm.SearchText = "sc";

        Assert.Same(detail, vm.Detail);
    }

    [Fact]
    public void A_refresh_rebuilds_the_pane_for_the_kept_selection()
    {
        var vm = Create();
        var detail = SelectOne(vm, "Main");

        vm.Load(new PackageIndex([Rec(Addon, "Scene.Main.1")]));

        var rebuilt = Assert.IsType<PackageDetailViewModel>(vm.Detail);
        Assert.NotSame(detail, rebuilt);
        Assert.Equal("Dependencies · none", rebuilt.DependenciesHeader);
    }

    [Fact]
    public void Clear_all_brings_back_packages_hidden_by_search_and_filters()
    {
        var vm = Create();
        vm.SearchText = "nothing like this";
        vm.ShowAddonPackages = false;

        Assert.True(vm.NoMatches);
        Assert.False(vm.IsEmpty);
        vm.ClearAllCommand.Execute(null);

        Assert.False(vm.NoMatches);
        Assert.Equal("", vm.SearchText);
        Assert.Equal(4, vm.Rows.Count);
    }

    [Theory]
    [InlineData(0, 0, 0, null)]
    [InlineData(2, 0, 0, "2 scenes")]
    [InlineData(1, 1, 0, "1 scene (1 person)")]
    [InlineData(0, 0, 5, "5 morphs")]
    public void Contents_text(int scenes, int persons, int morphs, string? expected)
    {
        var content = new IndexContent
        {
            Scenes = Enumerable.Range(0, scenes).Select(i => new IndexScene($"s{i}.json", i == 0 ? persons : 0)).ToList(),
            Morphs = morphs,
        };

        Assert.Equal(expected ?? "No scenes, looks or assets", PackageDetailViewModel.ContentsText(content));
    }

    private static IndexRecord Rec(
        string root, string fullName, string[]? deps = null, string[]? all = null,
        PackageLocation location = PackageLocation.AddonPackages, IndexContent? content = null,
        string? description = null, string? license = null)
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
            Dependencies = deps ?? [],
            AllDependencies = all ?? deps ?? [],
            Content = content,
            Description = description,
            LicenseType = license,
        };
    }
}
