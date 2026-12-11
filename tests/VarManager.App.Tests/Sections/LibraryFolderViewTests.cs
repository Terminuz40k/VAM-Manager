using System.Diagnostics;
using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

[Collection(TimingCollection.Name)]
public class LibraryFolderViewTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly ListViewState _state = new();

    private LibrarySectionViewModel Create(PackageIndex? index = null)
    {
        var vm = new LibrarySectionViewModel(_state, () => Addon);
        vm.Load(index ?? new PackageIndex(
        [
            Rec(@"Top.Pkg.1.var"),
            Rec(@"Looks\Velvet.Noor.2.var"),
            Rec(@"Looks\Velvet.Clara.4.var"),
            Rec(@"Looks\Old\Velvet.Ann.1.var"),
            Rec(@"Looks\Old\Deeper\Velvet.Bea.1.var"),
            Rec(@"Hair\AcidBubbles.Hair.2.var"),
            new IndexRecord { Path = @"D:\Archive\Arch\Arch.Pkg.1.var", Location = PackageLocation.Archive, FullName = "Arch.Pkg.1", Creator = "Arch", Package = "Pkg", Version = 1 },
        ]));
        return vm;
    }

    private static string[] Names(LibrarySectionViewModel vm) => vm.Rows.Select(r => r.SearchText).Order().ToArray();

    private static FolderNodeViewModel Node(LibrarySectionViewModel vm, params string[] names)
    {
        var node = vm.FolderTree[1];
        foreach (var name in names)
            node = node.Children.Single(c => c.Name == name);
        return node;
    }

    [Fact]
    public void The_tree_mirrors_the_subfolders_with_counts_that_include_subfolders()
    {
        var vm = Create();

        Assert.Equal(["All packages", "AddonPackages"], vm.FolderTree.Select(n => n.Name));
        Assert.Equal(7, vm.FolderTree[0].Count);
        Assert.Equal(6, vm.FolderTree[1].Count);
        Assert.Equal(["Hair", "Looks"], vm.FolderTree[1].Children.Select(n => n.Name));
        Assert.Equal(4, Node(vm, "Looks").Count);
        Assert.Equal(2, Node(vm, "Looks", "Old").Count);
        Assert.Equal(1, Node(vm, "Looks", "Old", "Deeper").Count);
        Assert.Equal(@"Looks\Old\Deeper", Node(vm, "Looks", "Old", "Deeper").Path);
    }

    [Fact]
    public void Choosing_a_folder_shows_it_and_its_subfolders()
    {
        var vm = Create();
        vm.IsFolderView = true;

        Node(vm, "Looks", "Old").IsSelected = true;

        Assert.Equal(["Velvet.Ann", "Velvet.Bea"], Names(vm));
        Assert.Equal(@"Looks\Old", vm.SelectedFolder);
        Assert.False(vm.FolderTree[0].IsSelected);
    }

    [Fact]
    public void Without_include_subfolders_only_the_folder_itself_shows()
    {
        var vm = Create();
        vm.IsFolderView = true;
        vm.SelectFolder("Looks");

        vm.IncludeSubfolders = false;
        Assert.Equal(["Velvet.Clara", "Velvet.Noor"], Names(vm));

        vm.SelectFolder("");
        Assert.Equal(["Top.Pkg"], Names(vm));
    }

    [Fact]
    public void AddonPackages_with_subfolders_shows_everything_installed_and_all_packages_shows_everything()
    {
        var vm = Create();
        vm.IsFolderView = true;

        vm.SelectFolder("");
        Assert.Equal(6, vm.Rows.Count);

        vm.SelectFolder(null);
        Assert.Equal(7, vm.Rows.Count);
        Assert.Null(vm.SelectedFolder);
    }

    [Fact]
    public void Flat_view_ignores_the_chosen_folder_and_switching_keeps_search_filters_and_selection()
    {
        var vm = Create();
        vm.IsFolderView = true;
        vm.SelectFolder("Looks");
        vm.SearchText = "velvet";
        vm.MissingOnly = false;
        vm.Selection.Click(vm.Rows.Single(r => r.Package == "Noor"), ctrl: false, shift: false);

        vm.IsFolderView = false;
        Assert.Equal(["Velvet.Ann", "Velvet.Bea", "Velvet.Clara", "Velvet.Noor"], Names(vm));
        Assert.Equal("velvet", vm.SearchText);
        Assert.Equal(1, vm.SelectedCount);

        vm.IsFolderView = true;
        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal("Looks", vm.SelectedFolder);
    }

    [Fact]
    public void Folder_search_and_location_filter_combine()
    {
        var vm = Create();
        vm.IsFolderView = true;
        vm.SelectFolder("Looks");

        vm.SearchText = "clara";

        Assert.Equal(["Velvet.Clara"], Names(vm));
        Assert.Equal("1 of 7 packages", vm.Summary);
    }

    [Fact]
    public void Mode_folder_and_expanded_folders_survive_a_reload_and_a_restart()
    {
        var vm = Create();
        vm.IsFolderView = true;
        vm.SelectFolder(@"Looks\Old");
        Node(vm, "Hair").IsExpanded = true;

        vm.Load(new PackageIndex([Rec(@"Looks\Old\Velvet.Ann.1.var"), Rec(@"Hair\X.Y.1.var"), Rec(@"Hair\Sub\X.Z.1.var")]));
        Assert.True(Node(vm, "Hair").IsExpanded);
        Assert.True(Node(vm, "Looks").IsExpanded);
        Assert.True(Node(vm, "Looks", "Old").IsSelected);

        var reopened = Create();
        Assert.True(reopened.IsFolderView);
        Assert.Equal(@"Looks\Old", reopened.SelectedFolder);
        Assert.Equal(["Velvet.Ann", "Velvet.Bea"], Names(reopened));
    }

    [Fact]
    public void A_chosen_folder_that_is_gone_falls_back_to_all_packages()
    {
        var vm = Create();
        vm.IsFolderView = true;
        vm.SelectFolder("Hair");

        vm.Load(new PackageIndex([Rec(@"Looks\A.B.1.var")]));

        Assert.Null(vm.SelectedFolder);
        Assert.True(vm.FolderTree[0].IsSelected);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public void Building_the_tree_for_ten_thousand_packages_is_fast()
    {
        var index = new PackageIndex(Enumerable.Range(0, 10_000)
            .Select(i => Rec($@"F{i % 20}\S{i % 7}\D{i % 3}\Creator{i % 400}.Package{i:D5}.1.var")));
        var vm = new LibrarySectionViewModel(new ListViewState { FolderView = true }, () => Addon);

        var watch = Stopwatch.StartNew();
        vm.Load(index);
        vm.SelectFolder(@"F3\S2");
        watch.Stop();

        Assert.Equal(20, vm.FolderTree[1].Children.Count);
        Assert.Equal(10_000, vm.FolderTree[1].Count);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");
    }

    private static IndexRecord Rec(string relative)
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
        };
    }
}
