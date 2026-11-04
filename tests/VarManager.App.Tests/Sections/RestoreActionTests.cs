using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class RestoreActionTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const string Inbox = @"D:\Downloads";

    private readonly List<IReadOnlyList<IndexRecord>> _calls = [];

    private static PackageIndex Index() => new(
    [
        Rec(Addon, "Scene.One.1", deps: ["Kept.Away.2", "Fresh.Download.1", "Gone.Pkg.1"]),
        Rec(Addon, "Scene.Two.1", deps: ["Kept.Away.2", "Old.Look.1"]),
        Rec(Archive, "Kept.Away.2", PackageLocation.Archive),
        Rec(Archive, "Old.Look.1", PackageLocation.Archive),
        Rec(Inbox, "Fresh.Download.1", PackageLocation.Inbox),
    ]);

    private Task<string> Restore(IReadOnlyList<IndexRecord> records)
    {
        _calls.Add(records);
        return Task.FromResult($"Staged {records.Count} to restore");
    }

    [Fact]
    public async Task Library_restores_only_archive_only_packages_in_the_selection()
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => Addon, restore: Restore);
        vm.Load(Index());
        vm.Selection.SelectAll();

        Assert.Equal("Restore 2", vm.RestoreButtonText);
        await vm.RestoreSelectedAsync();

        Assert.Equal(["Kept.Away.2", "Old.Look.1"], Assert.Single(_calls).Select(r => r.FullName).Order());
        Assert.Equal("Staged 2 to restore", vm.Notice);
    }

    [Fact]
    public void Library_offers_restore_only_for_archive_only_packages()
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => Addon, restore: Restore);
        vm.Load(Index());

        vm.Selection.Click(vm.Rows.Single(r => r.Package == "One"), ctrl: false, shift: false);
        Assert.False(vm.CanRestore);
        Assert.False(Assert.IsType<PackageDetailViewModel>(vm.Detail).IsArchiveFile);

        vm.Selection.Click(vm.Rows.Single(r => r.Package == "Away"), ctrl: false, shift: false);
        Assert.True(vm.CanRestore);
        Assert.True(Assert.IsType<PackageDetailViewModel>(vm.Detail).IsArchiveFile);
    }

    [Fact]
    public async Task Missing_report_restores_one_dependency_from_its_pane()
    {
        var vm = new MissingSectionViewModel(_ => { }, Restore);
        vm.Load(Index());

        vm.SelectedRow = vm.Rows.Single(r => r.Name == "Kept.Away.2");
        var detail = Assert.IsType<MissingDetailViewModel>(vm.Detail);
        Assert.True(detail.CanRestore);
        detail.RestoreCommand!.Execute(null);
        await Task.Yield();

        Assert.Equal(["Kept.Away.2"], Assert.Single(_calls).Select(r => r.FullName));
        Assert.Equal("Staged 1 to restore", vm.Notice);
    }

    [Fact]
    public async Task Missing_report_restore_all_takes_every_listed_dependency_the_archive_holds()
    {
        var vm = new MissingSectionViewModel(_ => { }, Restore);
        vm.Load(Index());

        Assert.Equal("Restore 2 from archive", vm.RestoreAllText);
        Assert.True(vm.CanRestoreAll);
        vm.RestoreAllCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(["Kept.Away.2", "Old.Look.1"], Assert.Single(_calls).Select(r => r.FullName).Order());

        vm.SearchText = "gone";
        Assert.False(vm.CanRestoreAll);
    }

    [Fact]
    public void A_dependency_only_in_the_inbox_points_to_the_inbox_instead_of_restoring()
    {
        var vm = new MissingSectionViewModel(_ => { }, Restore);
        vm.Load(Index());

        vm.SelectedRow = vm.Rows.Single(r => r.Name == "Fresh.Download.1");
        var detail = Assert.IsType<MissingDetailViewModel>(vm.Detail);

        Assert.False(detail.CanRestore);
        Assert.Equal("It is in the inbox: import it from there.", detail.CopyNote);
    }

    private static IndexRecord Rec(string root, string fullName, PackageLocation location = PackageLocation.AddonPackages, string[]? deps = null)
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
        };
    }
}
