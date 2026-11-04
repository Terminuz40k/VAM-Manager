using VarManager.App.Sections;
using VarManager.Core.Archive;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class LibraryArchiveActionTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly List<IReadOnlyList<IndexRecord>> _calls = [];

    private LibrarySectionViewModel Create(bool canArchive = true)
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => Addon, archive: canArchive ? Stage : null);
        vm.Load(new PackageIndex([Rec(Addon, "Kestrel.Hana.1"), Rec(Addon, "Velvet.Noor.1"), Rec(Archive, "Gone.Away.1", PackageLocation.Archive)]));
        return vm;
    }

    private Task<string> Stage(IReadOnlyList<IndexRecord> records)
    {
        _calls.Add(records);
        return Task.FromResult($"Staged {records.Count} for archiving");
    }

    [Fact]
    public async Task Archive_stages_only_the_installed_packages_in_the_selection_and_shows_a_notice()
    {
        var vm = Create();
        vm.Selection.SelectAll();

        Assert.Equal("Archive 2", vm.ArchiveButtonText);
        await vm.ArchiveSelectedAsync();

        Assert.Equal(["Kestrel.Hana.1", "Velvet.Noor.1"], Assert.Single(_calls).Select(r => r.FullName).Order());
        Assert.Equal("Staged 2 for archiving", vm.Notice);
        Assert.True(vm.HasNotice);

        vm.DismissNoticeCommand.Execute(null);
        Assert.False(vm.HasNotice);
    }

    [Fact]
    public void Archive_is_unavailable_without_an_installed_package_or_a_queue()
    {
        var vm = Create();
        Assert.False(vm.CanArchive);

        vm.Selection.Click(vm.Rows.Single(r => r.Package == "Away"), ctrl: false, shift: false);
        Assert.False(vm.CanArchive);

        vm.Selection.Click(vm.Rows.Single(r => r.Package == "Hana"), ctrl: false, shift: false);
        Assert.True(vm.CanArchive);
        Assert.Equal("Archive", vm.ArchiveButtonText);

        var noQueue = Create(canArchive: false);
        noQueue.Selection.SelectAll();
        Assert.False(noQueue.CanArchive);
    }

    [Fact]
    public void The_detail_panes_offer_the_library_archive_action()
    {
        var vm = Create();

        vm.Selection.Click(vm.Rows.Single(r => r.Package == "Hana"), ctrl: false, shift: false);
        Assert.Same(vm, Assert.IsType<PackageDetailViewModel>(vm.Detail).Actions);

        vm.Selection.SelectAll();
        Assert.Same(vm, Assert.IsType<SelectionDetailViewModel>(vm.Detail).Actions);
    }

    [Fact]
    public void The_notice_counts_what_was_staged_skipped_and_in_conflict()
    {
        IndexRecord R(string name) => Rec(Addon, name);
        var plan = new List<ArchivePlanItem>
        {
            new(R("A.A.1"), ArchivePlanOutcome.Staged, "d"),
            new(R("B.B.1"), ArchivePlanOutcome.Staged, "d"),
            new(R("C.C.1"), ArchivePlanOutcome.AlreadyArchived, "d"),
            new(R("D.D.1"), ArchivePlanOutcome.Conflict, "d"),
        };

        Assert.Equal(
            "Staged 1 for archiving · 1 already in the queue · 1 already archived · conflict: D.D.1 (a different file with that name is in the archive; it is not copied)",
            ArchiveNotice.For(plan, staged: 1));
        Assert.Equal("Nothing new to archive · 1 already archived", ArchiveNotice.For([plan[2]], staged: 0));
    }

    private static IndexRecord Rec(string root, string fullName, PackageLocation location = PackageLocation.AddonPackages)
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
        };
    }
}
