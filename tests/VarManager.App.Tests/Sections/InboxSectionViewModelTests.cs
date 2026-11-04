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

        Assert.Same(Row(vm, "Dup.A.1"), vm.Detail);
        vm.SetSelection([]);
        Assert.Null(vm.Detail);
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
