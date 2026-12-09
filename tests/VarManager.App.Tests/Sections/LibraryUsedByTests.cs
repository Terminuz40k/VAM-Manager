using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Settings;
using VarManager.Core.Shared;

namespace VarManager.App.Tests.Sections;

/// <summary>D18-6: the Used by column, tile badge, the split used-by list, the switch and Select all.</summary>
public class LibraryUsedByTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const string Keep = @"D:\Keep";

    private readonly ListViewState _state = new();
    private OwnContentIndex? _own;

    private static readonly IndexContent LookContent = new() { AppearancePresets = 1 };
    private static readonly IndexContent SceneContent = new() { Scenes = [new IndexScene("Saves/scene/a.json", 2)] };

    private LibrarySectionViewModel Create(PackageIndex? index = null)
    {
        var vm = new LibrarySectionViewModel(_state, () => Addon, _ => { }, _ => { },
            looks: r => new LookVerdict(r.Content?.AppearancePresets > 0, "", false))
        {
            OwnContent = () => _own,
        };
        vm.Load(index ?? Library());
        return vm;
    }

    private static PackageIndex Library(params IndexRecord[] extra) => new(
    [
        Rec(Addon, "Weaver.Dress.2"),
        Rec(Addon, "Weaver.Dress.3"),
        Rec(Addon, "Kestrel.Hana.1", deps: ["Weaver.Dress.latest"], content: LookContent),
        Rec(Addon, "Kestrel.Mira.1", deps: ["Weaver.Dress.min2"], content: LookContent),
        Rec(Addon, "Velvet.Evening.1", deps: ["Weaver.Dress.3"], content: SceneContent),
        Rec(Addon, "Velvet.Pinned.1", deps: ["Weaver.Dress.2"], content: SceneContent),
        Rec(Addon, "Other.Bundle.1", deps: ["Weaver.Dress.latest"]),
        Rec(Archive, "Kestrel.Stored.1", deps: ["Weaver.Dress.latest"], location: PackageLocation.Archive, content: LookContent),
        Rec(Keep, "Kestrel.Parked.1", deps: ["Weaver.Dress.min1"], location: PackageLocation.Keep, content: LookContent),
        .. extra,
    ]);

    private static PackageRowViewModel Row(LibrarySectionViewModel vm, string fullName) =>
        vm.Rows.Single(r => r.Record.FullName == fullName);

    private static PackageDetailViewModel SelectOne(LibrarySectionViewModel vm, string fullName)
    {
        vm.Selection.Click(Row(vm, fullName), ctrl: false, shift: false);
        return Assert.IsType<PackageDetailViewModel>(vm.Detail);
    }

    [Fact]
    public void Rows_carry_the_count_for_the_column_and_badge()
    {
        _state.AllVersions = true;
        var vm = Create();

        var dress = Row(vm, "Weaver.Dress.3");
        Assert.Equal(4, dress.UsedByCount);
        Assert.Equal("4", dress.UsedByText);
        Assert.Equal("Used by 4", dress.UsedByBadgeText);
        Assert.True(dress.IsUsed);
        // An exact reference pins the older version.
        Assert.Equal(1, Row(vm, "Weaver.Dress.2").UsedByCount);
        Assert.False(Row(vm, "Kestrel.Hana.1").IsUsed);
        Assert.Equal("", Row(vm, "Kestrel.Hana.1").UsedByText);
    }

    [Fact]
    public void Sorting_by_used_by_puts_the_most_used_first()
    {
        _state.AllVersions = true;
        var vm = Create();

        vm.SortBy(LibrarySectionViewModel.UsedByColumn);

        Assert.Equal(["Weaver.Dress.3", "Weaver.Dress.2"], vm.Rows.Take(2).Select(r => r.Record.FullName));
        vm.SortBy(LibrarySectionViewModel.UsedByColumn);
        Assert.Equal("Weaver.Dress.3", vm.Rows[^1].Record.FullName);
    }

    [Fact]
    public void The_list_is_split_into_looks_scenes_other_packages_and_your_own_content()
    {
        _own = new OwnContentIndex([new OwnContentFile { Path = @"C:\VaM\Saves\scene\Mine.json", References = ["Weaver.Dress.latest"] }]);
        var vm = Create();

        var detail = SelectOne(vm, "Weaver.Dress.3");

        Assert.Equal("Used by · 5", detail.UsedByHeader);
        Assert.Equal(["Looks (2)", "Scenes (1)", "Other packages (1)", "Your own content (1)"], detail.UsedByGroups.Select(g => g.Header));
        Assert.Equal(["Kestrel.Hana.1", "Kestrel.Mira.1"], detail.UsedByGroups[0].Items.Select(i => i.Name));
        Assert.Equal(["Mine.json"], detail.UsedByGroups[3].Items.Select(i => i.Name));
        Assert.Equal("Select all 4", detail.SelectUsersText);
        Assert.Equal(5, detail.UsedByCount);
    }

    [Fact]
    public void Own_content_read_after_the_packages_is_counted_on_recount()
    {
        var vm = Create();
        Assert.Equal(4, Row(vm, "Weaver.Dress.3").UsedByCount);

        _own = new OwnContentIndex([new OwnContentFile { Path = @"C:\VaM\Saves\scene\Mine.json", References = ["Weaver.Dress.min3"] }]);
        vm.RecountUsedBy();

        Assert.Equal(5, Row(vm, "Weaver.Dress.3").UsedByCount);
    }

    [Fact]
    public void The_switch_adds_archived_and_kept_packages_and_is_remembered()
    {
        var vm = Create();
        var detail = SelectOne(vm, "Weaver.Dress.3");
        Assert.Equal(4, detail.UsedByCount);

        vm.UsedByIncludesStored = true;

        Assert.True(_state.UsedByIncludesStored);
        Assert.Equal(6, Row(vm, "Weaver.Dress.3").UsedByCount);
        var rebuilt = Assert.IsType<PackageDetailViewModel>(vm.Detail);
        Assert.NotSame(detail, rebuilt);
        Assert.True(rebuilt.IncludesStored);
        Assert.Equal("Looks (4)", rebuilt.UsedByGroups[0].Header);
        var stored = rebuilt.UsedByGroups[0].Items.Single(i => i.Name == "Kestrel.Stored.1");
        Assert.Equal("In archive", stored.Status);
        Assert.Equal("In Keep folder", rebuilt.UsedByGroups[0].Items.Single(i => i.Name == "Kestrel.Parked.1").Status);

        vm.UsedByIncludesStored = false;
        Assert.Equal(4, Row(vm, "Weaver.Dress.3").UsedByCount);
    }

    [Fact]
    public void Sorted_by_used_by_the_list_re_sorts_when_the_switch_or_a_recount_changes_counts()
    {
        _state.AllVersions = true;
        var vm = Create(Library(
            Rec(Addon, "Weaver.Hat.1"),
            Rec(Archive, "Kestrel.OldA.1", deps: ["Weaver.Hat.1"], location: PackageLocation.Archive),
            Rec(Archive, "Kestrel.OldB.1", deps: ["Weaver.Hat.1"], location: PackageLocation.Archive)));
        vm.SortBy(LibrarySectionViewModel.UsedByColumn);
        Assert.Equal(["Weaver.Dress.3", "Weaver.Dress.2"], vm.Rows.Take(2).Select(r => r.Record.FullName));

        // With archived and kept users the hat (2) passes the older dress (1).
        vm.UsedByIncludesStored = true;
        Assert.Equal(["Weaver.Dress.3", "Weaver.Hat.1", "Weaver.Dress.2"], vm.Rows.Take(3).Select(r => r.Record.FullName));

        // Your own scenes read later put the hat on top.
        _own = new OwnContentIndex(Enumerable.Range(0, 6)
            .Select(i => new OwnContentFile { Path = $@"C:\VaM\Saves\scene\Hat{i}.json", References = ["Weaver.Hat.1"] }));
        vm.RecountUsedBy();
        Assert.Equal("Weaver.Hat.1", vm.Rows[0].Record.FullName);
    }

    [Fact]
    public void Counts_update_after_a_refresh()
    {
        var vm = Create();
        Assert.Equal(4, Row(vm, "Weaver.Dress.3").UsedByCount);

        vm.Load(Library(Rec(Addon, "Kestrel.New.1", deps: ["Weaver.Dress.3"], content: LookContent)));

        Assert.Equal(5, Row(vm, "Weaver.Dress.3").UsedByCount);
    }

    [Fact]
    public void Select_all_selects_the_users_and_clears_what_hides_them_without_staging_anything()
    {
        var vm = Create();
        vm.UsedByIncludesStored = true;
        vm.SearchText = "dress";
        var detail = SelectOne(vm, "Weaver.Dress.3");

        detail.SelectUsersCommand!.Execute(null);

        Assert.Equal("", vm.SearchText);
        Assert.True(vm.ShowKept);
        Assert.Equal(
            ["Kestrel.Hana.1", "Kestrel.Mira.1", "Kestrel.Parked.1", "Kestrel.Stored.1", "Other.Bundle.1", "Velvet.Evening.1"],
            vm.Selection.SelectedItems.Select(r => r.Record.FullName).Order(StringComparer.OrdinalIgnoreCase));
        // The selection pane with the usual actions; nothing was staged by selecting.
        Assert.IsType<SelectionDetailViewModel>(vm.Detail);
    }

    [Fact]
    public void Select_all_lists_every_version_when_a_user_is_not_its_package_newest()
    {
        var vm = Create(Library(Rec(Addon, "Kestrel.Hana.2", content: LookContent)));
        var detail = SelectOne(vm, "Weaver.Dress.3");

        detail.SelectUsersCommand!.Execute(null);

        Assert.True(vm.AllVersions);
        Assert.Contains(vm.Selection.SelectedItems, r => r.Record.FullName == "Kestrel.Hana.1");
        Assert.DoesNotContain(vm.Selection.SelectedItems, r => r.Record.FullName == "Kestrel.Hana.2");
    }

    private static IndexRecord Rec(
        string root, string fullName, string[]? deps = null,
        PackageLocation location = PackageLocation.AddonPackages, IndexContent? content = null)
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
            AllDependencies = deps ?? [],
            Content = content,
        };
    }
}
