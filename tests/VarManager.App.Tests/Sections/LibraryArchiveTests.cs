using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class LibraryArchiveTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly ListViewState _state = new();

    private LibrarySectionViewModel Create()
    {
        var vm = new LibrarySectionViewModel(_state, () => Addon);
        vm.Load(new PackageIndex(
        [
            Rec(Addon, "Solo.Only.1", hash: "a"),
            Rec(Addon, "Kestrel.Hana.1", hash: "b"),
            Rec(Archive, @"Kestrel\Kestrel.Hana.1", hash: "b"),
            Rec(Addon, "Velvet.Noor.1", hash: "c"),
            Rec(Archive, @"Velvet\Velvet.Noor.1", hash: "x"),
            Rec(Addon, "Moss.Grove.1"),
            Rec(Archive, @"Moss\Moss.Grove.1"),
            Rec(Archive, @"Gone\_reuploads\2026-10-30\Gone.Away.1", hash: "r"),
            Rec(Archive, @"Gone\Gone.Away.1", hash: "m"),
        ]));
        return vm;
    }

    private static PackageRowViewModel Row(LibrarySectionViewModel vm, string package) => vm.Rows.Single(r => r.Package == package);

    [Fact]
    public void Each_row_shows_its_archive_status()
    {
        var vm = Create();

        Assert.Equal("Not archived", Row(vm, "Only").ArchiveText);
        Assert.Equal("Archived", Row(vm, "Hana").ArchiveText);
        Assert.Equal("Differs", Row(vm, "Noor").ArchiveText);
        Assert.True(Row(vm, "Noor").ArchiveDiffers);
        Assert.Equal("Not checked", Row(vm, "Grove").ArchiveText);
        Assert.Equal("Archive only", Row(vm, "Away").ArchiveText);
    }

    [Fact]
    public void A_package_only_in_the_archive_shows_its_main_copy_not_the_re_upload()
    {
        var vm = Create();

        var away = Row(vm, "Away");

        Assert.False(away.Record.IsReupload);
        Assert.Equal(Path.Combine(Archive, @"Gone\Gone.Away.1.var"), away.Path);
        Assert.Single(vm.Rows, r => r.Package == "Away");
    }

    [Fact]
    public void Archive_filter_keeps_one_status_and_shows_a_chip()
    {
        var vm = Create();

        vm.ArchiveFilter = LibrarySectionViewModel.ArchiveFilters.Single(f => f.State == ArchiveState.NotArchived);

        Assert.Equal(["Only"], vm.Rows.Select(r => r.Package));
        Assert.Equal(1, vm.ActiveFilterCount);
        var chip = Assert.Single(vm.Chips);
        Assert.Equal("Archive: not archived", chip.Label);

        chip.Remove.Execute(null);
        Assert.Equal(5, vm.Rows.Count);
        Assert.Null(vm.ArchiveFilter.State);
    }

    [Fact]
    public void Sorting_by_archive_puts_what_needs_attention_first()
    {
        var vm = Create();

        vm.SortBy(LibrarySectionViewModel.ArchiveColumn);

        Assert.Equal(["Differs", "Not archived", "Not checked", "Archived", "Archive only"], vm.Rows.Select(r => r.ArchiveText));
    }

    [Fact]
    public void The_detail_pane_says_how_the_archive_copy_compares()
    {
        var vm = Create();

        vm.Selection.Click(Row(vm, "Noor"), ctrl: false, shift: false);

        Assert.Equal("Archive: the archive copy is a different file", Assert.IsType<PackageDetailViewModel>(vm.Detail).ArchiveText);
    }

    [Fact]
    public void The_status_bar_names_the_archive_check()
    {
        var scan = new ScanStatusViewModel((_, _) => new TaskCompletionSource<RefreshOutcome>().Task, () => true, null);
        _ = scan.RefreshAsync();

        scan.OnProgress(new ScanProgress(12, 340, "a.var", ScanPhase.CheckingArchive));

        Assert.Equal("Checking archive 12 / 340", scan.Text);
    }

    private static IndexRecord Rec(string root, string relative, string? hash = null)
    {
        var fullName = Path.GetFileName(relative);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(root, relative + ".var"),
            Location = root == Archive ? PackageLocation.Archive : PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
            Sha256 = hash,
        };
    }
}
