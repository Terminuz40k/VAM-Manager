using VarManager.App.Sections;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;

namespace VarManager.App.Tests.Sections;

public sealed class PendingSectionViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vm-pending-" + Guid.NewGuid().ToString("N"));
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly FakeVam _vam = new();
    private readonly ActionLog _log;
    private readonly PendingQueue _queue;

    public PendingSectionViewModelTests()
    {
        _addon = Directory.CreateDirectory(Path.Combine(_root, "VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(Path.Combine(_root, "Archive")).FullName;
        _data = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        _log = new ActionLog(_data);
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), _vam, new FakeRecycleBin()), _log);
        _queue = new PendingQueue(_data, fileOps, _vam, () => new QueueLocations(_addon, _archive, null));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Addon(string name, int size = 100)
    {
        var path = Path.Combine(_addon, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private PendingEntry StageArchive(string name) =>
        _queue.Stage("Archive", $"Archive {name}", [PendingStep.Copy(Addon(name), Path.Combine(_archive, name))]);

    [Fact]
    public void A_bulk_group_shows_its_count_and_total_size_and_removes_as_a_whole()
    {
        var vm = new PendingSectionViewModel(_queue);
        foreach (var (name, size) in new[] { ("Kestrel.Hana.1.var", 1000), ("Kestrel.Mei.1.var", 2000) })
            _queue.Stage("Disable", $"Disable {name}", [PendingStep.Recycle(Addon(name, size))], group: "Disable · creator Kestrel");
        _queue.Stage("Disable", "Disable Velvet.Noor.1", [PendingStep.Recycle(Addon("Velvet.Noor.1.var", 500))]);

        Assert.Equal(["Disable · creator Kestrel · 2 · 2,9 KB", "Archive · 1 · 500 B"],
            vm.Groups.Select(g => g.Header.Replace('.', ',')));

        vm.Groups[0].RemoveAllCommand.Execute(null);

        Assert.Equal(["Disable Velvet.Noor.1"], _queue.Entries.Select(e => e.Title));
    }

    [Fact]
    public async Task Apply_from_a_notice_runs_the_Pending_Apply_and_reports_in_the_notice()
    {
        var pending = new PendingSectionViewModel(_queue);
        var quick = new QuickApplyViewModel(_queue, pending);
        var library = new LibrarySectionViewModel(new VarManager.Core.Settings.ListViewState(), () => _addon) { QuickApply = quick };
        Assert.False(quick.HasPending);

        StageArchive("A.One.1.var");
        StageArchive("B.Two.1.var");
        Assert.True(quick.CanApply);
        Assert.Equal("Apply 2", quick.ButtonText);

        _vam.Running = true;
        await library.ApplyNowAsync();
        Assert.StartsWith("VaM is running", library.Notice);
        Assert.Equal(2, _queue.Count);

        _vam.Running = false;
        await library.ApplyNowAsync();
        Assert.StartsWith("Apply finished: 2 done", library.Notice);
        Assert.Equal(0, _queue.Count);
        Assert.True(File.Exists(Path.Combine(_archive, "A.One.1.var")));
        Assert.False(quick.HasPending);
        Assert.Equal("Apply finished", pending.LastRun!.Title);
    }

    [Fact]
    public async Task A_backup_warning_before_Apply_is_shown_and_Apply_goes_ahead()
    {
        var calls = 0;
        var vm = new PendingSectionViewModel(_queue) { BeforeApply = () => { calls++; return Task.FromResult<string?>("No backup was made before this Apply."); } };
        StageArchive("A.One.1.var");

        await vm.RunAsync(dryRun: true, allowWhileVamRunning: false);
        Assert.Equal(0, calls);

        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.Equal(1, calls);
        Assert.True(vm.HasBackupWarning);
        Assert.Equal("No backup was made before this Apply.", vm.BackupWarning);
        Assert.Equal(0, _queue.Count);
        Assert.True(File.Exists(Path.Combine(_archive, "A.One.1.var")));
    }

    [Fact]
    public void Badge_follows_the_queue()
    {
        var vm = new PendingSectionViewModel(_queue);
        Assert.Equal(0, vm.Badge);
        Assert.True(vm.IsEmpty);

        var a = StageArchive("A.One.1.var");
        StageArchive("B.Two.1.var");
        Assert.Equal(2, vm.Badge);
        Assert.False(vm.IsEmpty);

        _queue.Remove(a.Id);
        Assert.Equal(1, vm.Badge);
    }

    [Fact]
    public void Entries_are_grouped_by_action_with_warnings_and_conflicts()
    {
        StageArchive("A.One.1.var");
        var b = Addon("B.Two.1.var");
        _queue.Stage("Disable", "Disable B.Two.1", [PendingStep.Move(b, b + ".disabled")], ["Needed by 3 enabled packages"]);
        _queue.Stage("Delete", "Delete B.Two.1", [PendingStep.Recycle(b)]);

        var vm = new PendingSectionViewModel(_queue);

        Assert.Equal(["Archive", "Disable", "Delete"], vm.Groups.Select(g => g.Action));
        var disable = vm.Groups[1].Entries.Single();
        Assert.Equal(["Needed by 3 enabled packages"], disable.Warnings);
        Assert.StartsWith(PendingQueue.ConflictPrefix, disable.Conflict);
        Assert.StartsWith("Move ", Assert.Single(disable.Steps).Text);
        Assert.Equal("Copy to archive · 1 · 100 B", vm.Groups[0].Header);
        Assert.Equal("3 changes · 300 B", vm.Summary);
    }

    [Fact]
    public void Remove_and_clear_change_the_queue()
    {
        StageArchive("A.One.1.var");
        StageArchive("B.Two.1.var");
        var b = Addon("C.Three.1.var");
        _queue.Stage("Delete", "Delete C.Three.1", [PendingStep.Recycle(b)]);
        var vm = new PendingSectionViewModel(_queue);

        vm.Groups[0].Entries[0].RemoveCommand.Execute(null);
        Assert.Equal(2, vm.Badge);

        vm.Groups.Single(g => g.Action == "Delete").RemoveAllCommand.Execute(null);
        Assert.Equal(["Archive"], vm.Groups.Select(g => g.Action));

        vm.ClearCommand.Execute(null);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Groups);
    }

    [Fact]
    public async Task Dry_run_changes_nothing_and_shows_what_would_happen()
    {
        StageArchive("A.One.1.var");
        var vm = new PendingSectionViewModel(_queue);

        await vm.RunAsync(dryRun: true, allowWhileVamRunning: false);

        Assert.False(File.Exists(Path.Combine(_archive, "A.One.1.var")));
        Assert.Equal(1, vm.Badge);
        var run = vm.LastRun!;
        Assert.True(run.DryRun);
        Assert.Equal("Would run", Assert.Single(run.Results).Status);
        Assert.Contains("archive +100 B", run.Summary);
    }

    [Fact]
    public async Task Apply_shows_a_result_per_entry_and_writes_the_action_log()
    {
        StageArchive("A.One.1.var");
        var gone = StageArchive("B.Two.1.var");
        File.Delete(gone.Steps[0].Source);
        var applied = 0;
        var vm = new PendingSectionViewModel(_queue, _ =>
        {
            applied++;
            return Task.FromResult<string?>("New imports need 2 missing dependencies");
        });

        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.True(File.Exists(Path.Combine(_archive, "A.One.1.var")));
        Assert.Equal(
            [("Archive A.One.1.var", "Done"), ("Archive B.Two.1.var", "Skipped")],
            vm.LastRun!.Results.Select(r => (r.Title, r.Status)));
        Assert.Equal(PendingQueue.ChangedSinceStaging, vm.LastRun.Results[1].Reason);
        Assert.True(vm.LastRun.Results[1].IsProblem);
        // The applied entry leaves the queue; the skipped one stays for review.
        Assert.Equal(1, vm.Badge);
        Assert.Equal(1, applied);
        Assert.Equal("New imports need 2 missing dependencies", vm.LastRun.FollowUp);

        var logged = _log.ReadAll().Entries.Single();
        Assert.Equal(FileOpKind.Copy, logged.Action);
        Assert.Equal(FileOpOutcome.Done, logged.Result);
        Assert.False(logged.DryRun);
        Assert.Equal(Path.Combine(_archive, "A.One.1.var"), logged.Destination);
    }

    [Fact]
    public async Task Apply_is_blocked_while_VaM_runs_until_overridden()
    {
        StageArchive("A.One.1.var");
        _vam.Running = true;
        var vm = new PendingSectionViewModel(_queue);

        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.True(vm.LastRun!.BlockedByVam);
        Assert.Equal("Blocked", Assert.Single(vm.LastRun.Results).Status);
        Assert.Equal(1, vm.Badge);

        await vm.RunAsync(dryRun: false, allowWhileVamRunning: true);

        Assert.Equal("Done", Assert.Single(vm.LastRun!.Results).Status);
        Assert.Equal(0, vm.Badge);
    }

    [Fact]
    public async Task When_the_queue_cannot_be_saved_after_an_Apply_it_says_so_and_still_notes_what_was_applied()
    {
        StageArchive("A.One.1.var");
        QueueRunReport? noted = null;
        var vm = new PendingSectionViewModel(_queue, report =>
        {
            noted = report;
            return Task.FromResult<string?>(null);
        });

        using (new FileStream(Path.Combine(_data, PendingQueue.FileName + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
            await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(noted!.Entries).Status);
        Assert.Equal("Done", Assert.Single(vm.LastRun!.Results).Status);
        Assert.Contains("the list of pending changes couldn't be saved", vm.RunError);
        Assert.False(vm.IsRunning);
        Assert.Equal(0, vm.Badge);

        vm.DismissErrorCommand.Execute(null);
        Assert.False(vm.HasRunError);
    }

    [Fact]
    public async Task An_error_while_noting_an_Apply_is_shown_with_the_results()
    {
        StageArchive("A.One.1.var");
        var vm = new PendingSectionViewModel(_queue, _ => throw new InvalidOperationException("The list is in use."));

        var notice = await new QuickApplyViewModel(_queue, vm).ApplyAsync();

        Assert.Equal("Done", Assert.Single(vm.LastRun!.Results).Status);
        Assert.Contains("The list is in use.", vm.RunError);
        Assert.Contains("The list is in use.", notice);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task An_Apply_that_stops_with_an_error_shows_it_and_the_app_still_refreshes()
    {
        var broken = false;
        var fileOps = new FileOps(() => new FileOpsLocations(_addon, _archive), _vam, new FakeRecycleBin());
        var queue = new PendingQueue(_data, fileOps, _vam, () => broken ? throw new InvalidOperationException("Unexpected.") : new QueueLocations(_addon, _archive, null));
        queue.Stage("Archive", "A", [PendingStep.Copy(Addon("A.One.1.var"), Path.Combine(_archive, "A.One.1.var"))]);
        var refreshed = 0;
        var vm = new PendingSectionViewModel(queue, report =>
        {
            if (broken)
                Assert.Empty(report.Entries);
            refreshed++;
            return Task.FromResult<string?>(null);
        });
        broken = true;

        var quick = new QuickApplyViewModel(queue, vm);
        var notice = await quick.ApplyAsync();

        Assert.StartsWith("Apply stopped: Unexpected.", vm.RunError);
        Assert.Equal(vm.RunError, notice);
        Assert.True(quick.LastRunHadProblems);
        Assert.Equal(1, refreshed);
        Assert.Equal(1, vm.Badge);
        Assert.False(vm.IsRunning);
        Assert.True(vm.ApplyCommand.CanExecute(null));

        broken = false;
        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);
        Assert.False(vm.HasRunError);
        Assert.Equal("Done", Assert.Single(vm.LastRun!.Results).Status);
    }

    [Fact]
    public async Task Nothing_runs_with_an_empty_queue()
    {
        var vm = new PendingSectionViewModel(_queue);

        Assert.False(vm.ApplyCommand.CanExecute(null));
        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.Null(vm.LastRun);
    }

    [Fact]
    public void Run_summary_counts_outcomes_and_space()
    {
        var entry = new PendingEntry { Action = "Archive", Title = "Archive A", Steps = [PendingStep.Copy("a", "b")] };
        var report = new QueueRunReport(
            DryRun: false,
            [
                new EntryRunResult(entry, EntryRunStatus.Done, null, [new FileOpResult(FileOpKind.Move, @"C:\VaM\AddonPackages\a.var", @"D:\Archive\a.var", FileOpOutcome.Done, Size: 2048)]),
                new EntryRunResult(entry, EntryRunStatus.Failed, "Disk full", []),
            ],
            new SpaceChange(-2048, 2048, 0, 0));

        var run = new PendingRunViewModel(report);

        Assert.Equal("Apply finished", run.Title);
        Assert.Equal($"1 done, 1 failed · 1 copy or move · AddonPackages −{Formatting.Bytes(2048)}, archive +{Formatting.Bytes(2048)}", run.Summary);
        Assert.Equal(@"Move C:\VaM\AddonPackages\a.var → D:\Archive\a.var", Assert.Single(run.Results[0].Steps).Text);
    }

    [Fact]
    public void A_repack_result_lists_what_it_changed_one_item_per_line()
    {
        var entry = new PendingEntry { Action = "De-bloat", Title = "De-bloat Kestrel.Hana.1", Steps = [PendingStep.Copy("a", "b")] };
        var repack = new FileOpResult(FileOpKind.Replace, @"C:\VaM\AddonPackages\Kestrel.Hana.1.var", @"C:\VaM\AddonPackages\Kestrel.Hana.1.var", FileOpOutcome.WouldRun,
            Message: "Would remove 2 files (4 KB): Custom/Hair/a.vam, Custom/Hair/a.vab", DryRun: true,
            Details: ["Would remove 2 files (4 KB):", "• Custom/Hair/a.vam", "• Custom/Hair/a.vab"]);
        var report = new QueueRunReport(DryRun: true, [new EntryRunResult(entry, EntryRunStatus.WouldRun, null, [repack])], new SpaceChange(0, 0, 0, 0));

        var step = Assert.Single(new PendingRunViewModel(report).Results[0].Steps);

        Assert.Equal(@"Replace C:\VaM\AddonPackages\Kestrel.Hana.1.var", step.Text);
        Assert.Equal(["Would remove 2 files (4 KB):", "• Custom/Hair/a.vam", "• Custom/Hair/a.vab"], step.Details);
    }

    [Fact]
    public void Paths_inside_the_library_folders_are_shown_short()
    {
        var locations = new QueueLocations(@"C:\VaM\AddonPackages", @"D:\VAM backup", null);

        Assert.Equal(@"AddonPackages\Kestrel\Kestrel.Hana.3.var", PendingSectionViewModel.ShortPath(@"C:\VaM\AddonPackages\Kestrel\Kestrel.Hana.3.var", locations));
        Assert.Equal(@"Archive\Kestrel\Kestrel.Hana.3.var", PendingSectionViewModel.ShortPath(@"D:\VAM backup\Kestrel\Kestrel.Hana.3.var", locations));
        Assert.Equal(@"E:\elsewhere\a.var", PendingSectionViewModel.ShortPath(@"E:\elsewhere\a.var", locations));
    }

    [Fact]
    public void Entry_steps_show_short_paths_with_the_full_paths_as_tooltip()
    {
        StageArchive("A.One.1.var");
        var vm = new PendingSectionViewModel(_queue, locations: () => new QueueLocations(_addon, _archive, null));

        var step = vm.Groups[0].Entries[0].Steps[0];

        Assert.Equal(@"Copy AddonPackages\A.One.1.var → Archive\A.One.1.var", step.Text);
        Assert.Contains(_addon, step.FullText);
    }

    private sealed class FakeVam : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }

    private sealed class FakeRecycleBin : IRecycleBin
    {
        public void Send(string path) => File.Delete(path);
    }
}
