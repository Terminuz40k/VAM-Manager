using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

[Collection(TimingCollection.Name)]
public class LibrarySectionViewModelTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    // These tests are about files, so every version is its own row (D14-1 groups them by default).
    private readonly ListViewState _state = new() { AllVersions = true };
    private string? _copied;

    private LibrarySectionViewModel Create() => new(_state, () => Addon, text => _copied = text);

    private static PackageIndex Index() => new(
    [
        Rec(@"Velvet.Noor.2.var", size: 238, deps: ["Gone.X.1", "Gone.Y.1"]),
        Rec(@"Looks\Velvet.Clara.4.var", size: 201),
        Rec(@"Looks\Acid.Look.1.var", size: 50, deps: ["Velvet.Clara.latest"]),
        Rec(@"Sub\Deeper\Bob.Hair.10.var", size: 900, deps: ["Gone.Z.1"]),
        Rec(@"Bob.Hair.9.var", size: 10) with { Unreadable = true, Reason = "The zip is damaged" },
    ]);

    private static string[] Names(LibrarySectionViewModel vm) => vm.Rows.Select(r => $"{r.Creator}.{r.Package}.{r.Version}").ToArray();

    [Fact]
    public void Rows_are_sorted_by_creator_by_default()
    {
        var vm = Create();
        vm.Load(Index());

        Assert.Equal(["Acid.Look.1", "Bob.Hair.9", "Bob.Hair.10", "Velvet.Clara.4", "Velvet.Noor.2"], Names(vm));
        Assert.Equal("5 packages", vm.Summary);
    }

    [Fact]
    public void Folder_is_relative_to_AddonPackages()
    {
        var vm = Create();
        vm.Load(Index());

        Assert.Equal("(root)", vm.Rows.Single(r => r.Package == "Noor").Folder);
        Assert.Equal("Looks", vm.Rows.Single(r => r.Package == "Clara").Folder);
        Assert.Equal(@"Sub\Deeper", vm.Rows.Single(r => r.Version == 10).Folder);
    }

    [Fact]
    public void Dependency_status_counts_missing_and_marks_unreadable()
    {
        var vm = Create();
        vm.Load(Index());

        Assert.Equal("2 missing", vm.Rows.Single(r => r.Package == "Noor").DependencyText);
        Assert.Equal("OK", vm.Rows.Single(r => r.Package == "Look").DependencyText);
        Assert.Equal("Unreadable", vm.Rows.Single(r => r.Version == 9).DependencyText);
        Assert.True(vm.Rows.Single(r => r.Package == "Noor").HasMissingDependencies);
    }

    [Theory]
    [InlineData(LibrarySectionViewModel.CreatorColumn, "Acid.Look.1", "Velvet.Noor.2")]
    [InlineData(LibrarySectionViewModel.PackageColumn, "Velvet.Clara.4", "Velvet.Noor.2")]
    [InlineData(LibrarySectionViewModel.VersionColumn, "Acid.Look.1", "Bob.Hair.10")]
    [InlineData(LibrarySectionViewModel.SizeColumn, "Bob.Hair.9", "Bob.Hair.10")]
    [InlineData(LibrarySectionViewModel.FolderColumn, "Bob.Hair.9", "Bob.Hair.10")]
    [InlineData(LibrarySectionViewModel.DependenciesColumn, "Acid.Look.1", "Bob.Hair.9")]
    public void Every_column_sorts_and_a_second_click_reverses(string column, string first, string last)
    {
        var vm = Create();
        vm.Load(Index());

        vm.SortBy(column);
        if (column == LibrarySectionViewModel.CreatorColumn)
            vm.SortBy(column); // creator was already ascending, so the first click reversed it

        Assert.False(vm.SortDescending);
        Assert.Equal(first, Names(vm)[0]);
        Assert.Equal(last, Names(vm)[^1]);
        var ascending = vm.Rows.Select(r => Key(r, column)).ToList();

        vm.SortBy(column);

        // Reversed on the column; ties stay in name order.
        Assert.True(vm.SortDescending);
        Assert.Equal(ascending.AsEnumerable().Reverse(), vm.Rows.Select(r => Key(r, column)));
    }

    private static object? Key(PackageRowViewModel row, string column) => column switch
    {
        LibrarySectionViewModel.CreatorColumn => row.Creator,
        LibrarySectionViewModel.PackageColumn => row.Package,
        LibrarySectionViewModel.VersionColumn => row.Version,
        LibrarySectionViewModel.SizeColumn => row.Size,
        LibrarySectionViewModel.FolderColumn => row.Folder,
        _ => row.DependencyRank,
    };

    [Fact]
    public void Sort_order_is_remembered_in_the_list_state()
    {
        var vm = Create();
        vm.Load(Index());
        vm.SortBy(LibrarySectionViewModel.SizeColumn);
        vm.SortBy(LibrarySectionViewModel.SizeColumn);

        Assert.Equal(LibrarySectionViewModel.SizeColumn, _state.SortColumn);
        Assert.True(_state.SortDescending);

        var again = Create();
        again.Load(Index());
        Assert.Equal("Bob.Hair.10", Names(again)[0]);
    }

    [Fact]
    public void Header_checkbox_selects_only_what_the_filter_shows()
    {
        var vm = Create();
        vm.Load(Index());
        vm.SetFilter(r => r.Creator == "Velvet");

        vm.Selection.ToggleAll();

        Assert.Equal("2 of 5 packages", vm.Summary);
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal((238L + 201) * 1024 * 1024, vm.SelectedSize);
        vm.SetFilter(null);
        Assert.Equal(2, vm.SelectedCount);
        Assert.Null(vm.Selection.HeaderState);
    }

    [Fact]
    public void Selection_survives_a_reload_by_path_and_is_reported()
    {
        var vm = Create();
        var reported = 0;
        vm.SelectionChanged += (_, _) => reported++;
        vm.Load(Index());
        vm.Selection.Click(vm.Rows.Single(r => r.Package == "Clara"), false, false);
        Assert.True(reported > 0);

        vm.Load(Index());

        Assert.Equal("Clara", Assert.Single(vm.Selection.SelectedItems).Package);
        Assert.True(vm.Selection.SelectedItems[0].IsSelected);
    }

    [Fact]
    public void Copy_names_copies_the_selected_full_names()
    {
        var vm = Create();
        vm.Load(Index());
        Assert.False(vm.CopyNamesCommand.CanExecute(null));
        vm.Selection.Toggle(vm.Rows[0]);
        vm.Selection.Toggle(vm.Rows[1]);

        vm.CopyNamesCommand.Execute(null);

        Assert.Equal($"Acid.Look.1{Environment.NewLine}Bob.Hair.9", _copied);
    }

    [Fact]
    public void Ten_thousand_rows_load_and_sort_quickly()
    {
        var records = Enumerable.Range(0, 10_000)
            .Select(i => Rec($@"F{i % 7}\C{i % 300}.P{i}.{i % 13 + 1}.var", size: i % 500, deps: i % 10 == 0 ? [$"C{i % 300}.P{i + 1}.latest"] : null))
            .ToList();
        var vm = Create();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        vm.Load(new PackageIndex(records));
        foreach (var column in new[] { "package", "version", "size", "folder", "dependencies", "creator" })
            vm.SortBy(column);

        Assert.Equal(10_000, vm.Rows.Count);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.ElapsedMilliseconds < 3000, $"{watch.ElapsedMilliseconds} ms");
    }

    private static IndexRecord Rec(string relative, long size, string[]? deps = null)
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
            Size = size * 1024 * 1024,
            Dependencies = deps ?? [],
            AllDependencies = deps ?? [],
        };
    }
}
