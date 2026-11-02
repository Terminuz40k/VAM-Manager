using System.Diagnostics;
using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class LibrarySearchTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static LibrarySectionViewModel Create(PackageIndex? index = null)
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => Addon);
        vm.Load(index ?? new PackageIndex(
        [
            Rec(@"AcidBubbles.Look.1.var"),
            Rec(@"Looks\AcidBubbles.Hair.2.var", deps: ["Gone.X.1"]),
            Rec(@"Looks\Velvet.Noor.2.var"),
            Rec(@"Velvet.Clara.4.var") with { Unreadable = true, Reason = "damaged" },
            Rec(@"Sub\Kestrel.Looker.1.var", deps: ["Gone.Y.1"]),
        ]));
        return vm;
    }

    private static string[] Names(LibrarySectionViewModel vm) => vm.Rows.Select(r => r.SearchText).ToArray();

    [Theory]
    [InlineData("acid", new[] { "AcidBubbles.Hair", "AcidBubbles.Look" })]
    [InlineData("LOOK", new[] { "AcidBubbles.Look", "Kestrel.Looker" })]
    [InlineData("acid look", new[] { "AcidBubbles.Look" })]
    [InlineData("acidbubbles.look", new[] { "AcidBubbles.Look" })]
    [InlineData("noor", new[] { "Velvet.Noor" })]
    [InlineData("zzz", new string[0])]
    [InlineData("  ", new[] { "AcidBubbles.Hair", "AcidBubbles.Look", "Kestrel.Looker", "Velvet.Clara", "Velvet.Noor" })]
    public void Search_matches_every_word_in_creator_or_package(string search, string[] expected)
    {
        var vm = Create();

        vm.SearchText = search;

        Assert.Equal(expected, Names(vm));
    }

    [Fact]
    public void The_count_and_the_grid_follow_the_search()
    {
        var vm = Create();
        vm.GridWidth = 10_000;

        vm.SearchText = "velvet";

        Assert.Equal("2 of 5 packages", vm.Summary);
        Assert.Equal(2, vm.TileRows.Sum(r => r.Items.Count));

        vm.ClearSearchCommand.Execute(null);
        Assert.Equal("", vm.SearchText);
        Assert.Equal("5 packages", vm.Summary);
    }

    [Fact]
    public void Filters_narrow_by_folder_missing_dependencies_and_unreadable()
    {
        var vm = Create();
        Assert.Equal([LibrarySectionViewModel.AnyFolder, "(root)", "Looks", "Sub"], vm.FolderChoices);

        vm.FolderFilter = "Looks";
        Assert.Equal(["AcidBubbles.Hair", "Velvet.Noor"], Names(vm));

        vm.MissingOnly = true;
        Assert.Equal(["AcidBubbles.Hair"], Names(vm));

        vm.FolderFilter = LibrarySectionViewModel.AnyFolder;
        Assert.Null(vm.FolderFilter);
        Assert.Equal(["AcidBubbles.Hair", "Kestrel.Looker"], Names(vm));

        vm.MissingOnly = false;
        vm.UnreadableOnly = true;
        Assert.Equal(["Velvet.Clara"], Names(vm));
    }

    [Fact]
    public void Active_filters_show_as_chips_that_remove_themselves()
    {
        var vm = Create();
        Assert.Equal("Filters", vm.FiltersButtonText);
        Assert.False(vm.ClearFiltersCommand.CanExecute(null));

        vm.FolderFilter = "Looks";
        vm.MissingOnly = true;

        Assert.Equal(["Folder: Looks", "Missing dependencies"], vm.Chips.Select(c => c.Label));
        Assert.Equal("Filters · 2", vm.FiltersButtonText);

        vm.Chips[0].Remove.Execute(null);
        Assert.Null(vm.FolderFilter);
        Assert.Equal(["Missing dependencies"], vm.Chips.Select(c => c.Label));

        vm.ClearFiltersCommand.Execute(null);
        Assert.Empty(vm.Chips);
        Assert.False(vm.MissingOnly);
        Assert.Equal(5, vm.Rows.Count);
    }

    [Fact]
    public void Search_and_filters_combine()
    {
        var vm = Create();
        vm.SearchText = "acid";
        vm.MissingOnly = true;

        Assert.Equal(["AcidBubbles.Hair"], Names(vm));
    }

    [Fact]
    public void The_header_checkbox_selects_only_what_search_and_filters_show()
    {
        var vm = Create();
        vm.SearchText = "acid";

        vm.Selection.ToggleAll();

        Assert.Equal(2, vm.SelectedCount);
        vm.SearchText = "";
        Assert.Equal(2, vm.SelectedCount);
        Assert.Null(vm.Selection.HeaderState);
    }

    [Fact]
    public void Search_keeps_the_sort_order()
    {
        var vm = Create();
        vm.SortBy(LibrarySectionViewModel.PackageColumn);

        vm.SearchText = "acid";

        Assert.Equal(["AcidBubbles.Hair", "AcidBubbles.Look"], Names(vm));
        vm.SortBy(LibrarySectionViewModel.PackageColumn);
        Assert.Equal(["AcidBubbles.Look", "AcidBubbles.Hair"], Names(vm));
    }

    [Fact]
    public void A_folder_filter_for_a_folder_that_is_gone_is_dropped_on_reload()
    {
        var vm = Create();
        vm.FolderFilter = "Sub";

        vm.Load(new PackageIndex([Rec("A.B.1.var")]));

        Assert.Null(vm.FolderFilter);
        Assert.Empty(vm.Chips);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public void Typing_into_search_over_ten_thousand_packages_stays_fast()
    {
        var vm = Create(new PackageIndex(Enumerable.Range(0, 10_000)
            .Select(i => Rec($@"F{i % 9}\Creator{i % 400}.Package{i:D5}.{i % 7 + 1}.var"))));
        vm.GridWidth = 1200;
        var slowest = 0L;

        foreach (var text in new[] { "c", "cr", "cre", "crea", "creator1", "creator12", "creator123", "creator123 p", "creator123 package0", "" })
        {
            var watch = Stopwatch.StartNew();
            vm.SearchText = text;
            slowest = Math.Max(slowest, watch.ElapsedMilliseconds);
        }

        Assert.Equal(10_000, vm.Rows.Count);
        Assert.True(slowest < 100, $"slowest keystroke {slowest} ms");
    }

    private static IndexRecord Rec(string relative, string[]? deps = null)
    {
        var name = Path.GetFileNameWithoutExtension(relative).Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, relative),
            Location = PackageLocation.AddonPackages,
            FullName = string.Join('.', name),
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Dependencies = deps ?? [],
            AllDependencies = deps ?? [],
        };
    }
}
