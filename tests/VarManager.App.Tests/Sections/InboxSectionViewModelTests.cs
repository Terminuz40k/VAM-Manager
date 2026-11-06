using VarManager.App.Sections;
using VarManager.Core.Files;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;

namespace VarManager.App.Tests.Sections;

public sealed class InboxSectionViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vm-inbox-" + Guid.NewGuid().ToString("N"));
    private readonly string _inbox;
    private readonly string _archive;
    private readonly string _addon;
    private readonly PendingQueue _queue;
    private IReadOnlyList<InboxItem> _items = [];

    public InboxSectionViewModelTests()
    {
        _inbox = Directory.CreateDirectory(Path.Combine(_root, "Inbox")).FullName;
        _archive = Directory.CreateDirectory(Path.Combine(_root, "Archive")).FullName;
        _addon = Directory.CreateDirectory(Path.Combine(_root, "AddonPackages")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoRecycleBin()), new ActionLog(data));
        _queue = new PendingQueue(data, fileOps, new NotRunning(), () => new QueueLocations(_addon, _archive, _inbox));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private InboxItem Item(string fullName, InboxClass c)
    {
        var path = Path.Combine(_inbox, fullName + ".var");
        File.WriteAllText(path, fullName);
        var name = fullName.Split('.');
        var record = new IndexRecord
        {
            Path = path, Location = PackageLocation.Inbox, FullName = fullName,
            Creator = name[0], Package = name[1], Version = int.Parse(name[2]), Size = new FileInfo(path).Length,
        };
        return new InboxItem(record, c, [], null, null);
    }

    private async Task<InboxSectionViewModel> Loaded()
    {
        _items =
        [
            Item("Dup.A.1", InboxClass.Duplicate),
            Item("Re.B.1", InboxClass.Reupload),
            Item("Re.C.1", InboxClass.Reupload),
            Item("New.D.1", InboxClass.New),
            Item("Old.E.1", InboxClass.OlderVersion),
        ];
        var vm = new InboxSectionViewModel(_queue, _ => _items, () => _archive, () => _addon);
        await vm.LoadAsync(new PackageIndex());
        return vm;
    }

    private static InboxRowViewModel Row(InboxSectionViewModel vm, string name) => vm.Rows.Single(r => r.Record.FullName == name);

    [Fact]
    public async Task Badge_counts_the_inbox_and_each_file_gets_its_suggested_action()
    {
        var vm = await Loaded();

        Assert.Equal(5, vm.Badge);
        Assert.Equal(
            ["Delete", "Keep both", "Keep both", "Import", "Archive only"],
            vm.Rows.Select(r => r.Action.Name));
        Assert.Equal("5 files · 1 duplicate, 2 re-uploads, 1 older version, 1 new", vm.Summary);
    }

    [Fact]
    public async Task Tiles_share_the_selection_and_the_view_mode_is_remembered()
    {
        var state = new VarManager.Core.Settings.ListViewState();
        _items = [Item("Dup.A.1", InboxClass.Duplicate), Item("Re.B.1", InboxClass.Reupload), Item("New.D.1", InboxClass.New)];
        var vm = new InboxSectionViewModel(_queue, _ => _items, () => _archive, () => _addon, state: state);
        await vm.LoadAsync(new PackageIndex());

        Assert.True(vm.IsListMode);
        vm.IsGridMode = true;
        Assert.Equal("grid", state.ViewMode);

        vm.GridWidth = 2 * InboxSectionViewModel.TileSize + 20;
        Assert.Equal([2, 1], vm.TileRows.Select(r => r.Items.Count));

        vm.Selection.Click(Row(vm, "Re.B.1"), ctrl: false, shift: false);
        Assert.Same(Row(vm, "Re.B.1"), Assert.IsType<InboxFileDetailViewModel>(vm.Detail).Row);
        vm.Selection.Click(Row(vm, "New.D.1"), ctrl: true, shift: false);
        Assert.Equal(2, Assert.IsType<InboxSelectionViewModel>(vm.Detail).Rows.Count);
        Assert.True(Row(vm, "New.D.1").IsSelected);

        vm.SetSelection([Row(vm, "Dup.A.1")]);
        Assert.False(Row(vm, "New.D.1").IsSelected);
        Assert.True(Row(vm, "Dup.A.1").IsSelected);
    }

    [Fact]
    public async Task A_tile_shows_package_version_and_action()
    {
        var vm = await Loaded();
        var row = Row(vm, "New.D.1");

        Assert.Equal("New", row.Creator);
        Assert.Equal("D v1", row.Title);
        Assert.Equal("Action: Import", row.ActionText);
        row.Action = row.Actions.Single(a => a.Action == InboxAction.Skip);
        Assert.Equal("Action: Skip", row.ActionText);
    }

    [Fact]
    public async Task An_action_for_a_multi_selection_updates_every_selected_row()
    {
        var vm = await Loaded();
        var rows = new[] { Row(vm, "New.D.1"), Row(vm, "Old.E.1") };

        vm.SetSelection(rows);
        var pane = Assert.IsType<InboxSelectionViewModel>(vm.Detail);
        Assert.Null(pane.Action);
        pane.Action = pane.Actions.Single(a => a.Action == InboxAction.Skip);

        Assert.All(rows, r => Assert.Equal(InboxAction.Skip, r.Action.Action));
    }

    [Fact]
    public async Task Keep_both_is_offered_for_several_files_only_when_all_are_re_uploads()
    {
        var vm = await Loaded();

        vm.SetSelection([Row(vm, "Re.B.1"), Row(vm, "Re.C.1")]);
        Assert.Contains(InboxAction.KeepBoth, Assert.IsType<InboxSelectionViewModel>(vm.Detail).Actions.Select(a => a.Action));

        vm.SetSelection([Row(vm, "Re.B.1"), Row(vm, "New.D.1")]);
        var mixed = Assert.IsType<InboxSelectionViewModel>(vm.Detail);
        Assert.DoesNotContain(InboxAction.KeepBoth, mixed.Actions.Select(a => a.Action));
        Assert.Equal([InboxAction.Skip, InboxAction.Delete], mixed.Actions.Select(a => a.Action));
    }

    [Fact]
    public async Task Adding_stages_entries_but_nothing_runs_until_applied()
    {
        var vm = await Loaded();
        Row(vm, "Re.C.1").Action = InboxActionOption.For(InboxAction.Skip);

        vm.AddAllCommand.Execute(null);

        Assert.Equal(4, _queue.Count);
        Assert.All(_items, i => Assert.True(File.Exists(i.Record.Path)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_archive));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_addon));
        Assert.Equal("Added 4 to the queue · 1 skipped, left in the inbox", vm.Notice);
        Assert.True(Row(vm, "New.D.1").IsQueued);
        Assert.False(Row(vm, "Re.C.1").IsQueued);
    }

    [Fact]
    public async Task Adding_again_leaves_files_already_in_the_queue()
    {
        var vm = await Loaded();
        vm.SetSelection([Row(vm, "New.D.1")]);
        vm.AddSelectedCommand.Execute(null);

        vm.AddSelectedCommand.Execute(null);

        Assert.Equal(1, _queue.Count);
        Assert.Equal("Nothing added · 1 already in the queue", vm.Notice);
    }

    [Fact]
    public async Task A_chosen_action_survives_a_reload()
    {
        var vm = await Loaded();
        Row(vm, "New.D.1").Action = InboxActionOption.For(InboxAction.ArchiveOnly);

        await vm.LoadAsync(new PackageIndex());

        Assert.Equal(InboxAction.ArchiveOnly, Row(vm, "New.D.1").Action.Action);
    }

    [Fact]
    public async Task One_selected_file_shows_its_row_in_the_detail_pane()
    {
        var vm = await Loaded();

        vm.SetSelection([Row(vm, "Dup.A.1")]);

        Assert.Same(Row(vm, "Dup.A.1"), Assert.IsType<InboxFileDetailViewModel>(vm.Detail).Row);
        vm.SetSelection([]);
        Assert.Null(vm.Detail);
    }

    [Fact]
    public async Task A_re_upload_is_compared_with_its_same_name_copies_by_size_date_and_hash()
    {
        var archived = Path.Combine(_archive, "Re.B.1.var");
        File.WriteAllText(archived, "the archived upload");
        var copy = new IndexRecord { Path = archived, Location = PackageLocation.Archive, FullName = "Re.B.1", Size = 19 };
        var inbox = Item("Re.B.1", InboxClass.Reupload) with { SameName = [copy] };
        var row = new InboxRowViewModel(inbox, InboxAction.KeepBoth);

        var detail = new InboxFileDetailViewModel(row, path => path == archived ? "AAAA1111BBBB2222" : "CCCC3333DDDD4444");
        for (var i = 0; i < 100 && detail.Copies[0].Sha256 is null; i++)
            await Task.Delay(10);

        Assert.True(detail.HasComparison);
        Assert.Equal(["This file", "Archive"], detail.Copies.Select(c => c.Where));
        Assert.Equal(["cccc3333dddd", "aaaa1111bbbb"], detail.Copies.Select(c => c.HashText));
        Assert.False(detail.Copies[1].IsIdentical);
        Assert.Equal("19 bytes", detail.Copies[1].SizeText);
    }

    [Fact]
    public void Re_uploads_offer_keeping_both_and_switching()
    {
        var row = new InboxRowViewModel(Item("Re.B.1", InboxClass.Reupload), InboxAction.KeepBoth);

        Assert.Equal(["Keep both", "Keep both, switch", "Skip", "Delete"], row.Actions.Select(a => a.Name));
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Nothing is applied in these tests.");
    }
}
