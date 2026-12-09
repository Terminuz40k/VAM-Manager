using VarManager.App.Sections;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Undo;

namespace VarManager.App.Tests.Sections;

/// <summary>D18-1: "Undo this Apply" on Pending, and the Applies list with its undo preview on the Log screen.</summary>
public sealed class UndoApplyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vm-undo-" + Guid.NewGuid().ToString("N"));
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _toBeDeleted;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly PendingQueue _queue;
    private readonly UndoPlanner _planner;

    public UndoApplyTests()
    {
        _addon = Directory.CreateDirectory(Path.Combine(_root, "VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(Path.Combine(_root, "Archive")).FullName;
        _toBeDeleted = Directory.CreateDirectory(Path.Combine(_root, "To be deleted")).FullName;
        _data = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        _log = new ActionLog(_data);
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NoVam(), new Bin()), _log);
        _queue = new PendingQueue(_data, fileOps, new NoVam(), () => new QueueLocations(_addon, _archive, null, null, _toBeDeleted));
        _planner = new UndoPlanner(() => new QueueLocations(_addon, _archive, null, null, _toBeDeleted));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Addon(string name)
    {
        var path = Path.Combine(_addon, name);
        File.WriteAllText(path, name);
        return path;
    }

    private void StageDelete(string name) =>
        _queue.Stage("Delete", $"Delete {name}", [PendingStep.Move(Addon(name), Path.Combine(_toBeDeleted, name))]);

    private Task<UndoPlan> Plan(AppliedRun run) => Task.Run(() => _planner.Plan(run));

    private string Stage(UndoPlan plan) => UndoPlanner.Notice(plan, UndoPlanner.Stage(_queue, plan));

    private async Task<string> UndoById(Guid id) =>
        Stage(await Plan(ApplyHistory.From(_log.ReadAll().Entries).Single(r => r.ApplyId == id)));

    private LogSectionViewModel Log() => new(_log.ReadAll, Plan, Stage);

    // ---- Pending ----

    [Fact]
    public async Task Undo_this_Apply_stages_the_undo_as_a_group_and_applying_it_moves_the_file_back()
    {
        var vm = new PendingSectionViewModel(_queue) { UndoApply = UndoById };
        StageDelete("A.One.1.var");
        Assert.False(vm.CanUndoLastRun);

        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.True(vm.CanUndoLastRun);
        await vm.UndoLastApplyAsync();

        Assert.StartsWith("Staged the undo of 1 change", vm.UndoNotice);
        var group = Assert.Single(vm.Groups);
        Assert.StartsWith("Undo Apply of ", group.Action);
        Assert.Equal("Undo Delete A.One.1.var", Assert.Single(group.Entries).Title);

        await vm.RunAsync(dryRun: true, allowWhileVamRunning: false);
        Assert.Equal(EntryRunStatus.WouldRun, Assert.Single(vm.LastRun!.Report.Entries).Status);
        Assert.False(vm.CanUndoLastRun); // nothing to undo after a dry run
        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);
        Assert.True(File.Exists(Path.Combine(_addon, "A.One.1.var")));
    }

    [Fact]
    public async Task Without_the_app_s_undo_the_button_stays_hidden()
    {
        var vm = new PendingSectionViewModel(_queue);
        StageDelete("A.One.1.var");

        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        Assert.False(vm.CanUndoLastRun);
        Assert.False(vm.UndoLastApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Undoing_the_same_Apply_twice_says_it_is_queued_already()
    {
        var vm = new PendingSectionViewModel(_queue) { UndoApply = UndoById };
        StageDelete("A.One.1.var");
        await vm.RunAsync(dryRun: false, allowWhileVamRunning: false);

        await vm.UndoLastApplyAsync();
        await vm.UndoLastApplyAsync();

        Assert.StartsWith("The undo of this Apply is in the Pending queue already", vm.UndoNotice);
        Assert.Equal(1, _queue.Count);
    }

    // ---- Log ----

    [Fact]
    public async Task The_Log_lists_Applies_newest_first_and_previews_the_chosen_one()
    {
        StageDelete("A.One.1.var");
        _queue.Apply(false);
        _queue.Stage("Recycle", "Recycle junk", [PendingStep.Recycle(Addon("junk.txt"))]);
        StageDelete("B.Two.1.var");
        _queue.Apply(false);
        var vm = Log();

        await vm.ReloadAsync();

        Assert.True(vm.ShowApplies);
        Assert.Equal(2, vm.Applies.Count);
        Assert.Equal("Recycle, Delete · 2 changes", vm.Applies[0].Summary);
        Assert.Equal("Delete · 1 change", vm.Applies[1].Summary);
        Assert.Null(vm.Applies[0].Note);

        vm.SelectedApply = vm.Applies[0];
        await WaitFor(() => vm.Preview is not null);

        var preview = vm.Preview!;
        Assert.Equal(["Move B.Two.1.var back to " + _addon], preview.Undone);
        Assert.Contains("Recycle Bin", Assert.Single(preview.NotReversible));
        Assert.Empty(preview.Skipped);
        Assert.Equal("1 step can be undone · 1 can't be", preview.Summary);
    }

    [Fact]
    public async Task Undo_on_the_Log_stages_the_chosen_Apply()
    {
        StageDelete("A.One.1.var");
        _queue.Apply(false);
        StageDelete("B.Two.1.var");
        _queue.Apply(false);
        var vm = Log();
        await vm.ReloadAsync();

        await vm.UndoAsync(vm.Applies[1]);

        Assert.StartsWith("Staged the undo of 1 change", vm.UndoNotice);
        Assert.Equal("Undo Delete A.One.1.var", Assert.Single(_queue.Entries).Title);
    }

    [Fact]
    public async Task Undo_last_Apply_stages_the_newest()
    {
        StageDelete("A.One.1.var");
        _queue.Apply(false);
        StageDelete("B.Two.1.var");
        _queue.Apply(false);
        var vm = Log();
        await vm.ReloadAsync();

        Assert.True(vm.UndoLastCommand.CanExecute(null));
        vm.UndoLastCommand.Execute(null);
        await WaitFor(() => vm.HasUndoNotice);

        Assert.Equal("Undo Delete B.Two.1.var", Assert.Single(_queue.Entries).Title);
    }

    [Fact]
    public async Task A_changed_file_shows_as_skipped_and_nothing_is_staged()
    {
        StageDelete("A.One.1.var");
        _queue.Apply(false);
        File.WriteAllText(Path.Combine(_toBeDeleted, "A.One.1.var"), "edited since");
        var vm = Log();
        await vm.ReloadAsync();

        vm.SelectedApply = vm.Applies[0];
        await WaitFor(() => vm.Preview is not null);

        Assert.Single(vm.Preview!.Skipped);
        Assert.False(vm.UndoCommand.CanExecute(null));
        await vm.UndoAsync(vm.Applies[0]);
        Assert.StartsWith("Nothing in this Apply can be undone", vm.UndoNotice);
        Assert.Equal(0, _queue.Count);
    }

    [Fact]
    public async Task Older_log_lines_are_marked_as_grouped_by_time()
    {
        _log.Append(new ActionLogEntry
        {
            Timestamp = DateTimeOffset.Now,
            Action = FileOpKind.Move,
            Result = FileOpOutcome.Done,
            Source = Path.Combine(_addon, "old.var"),
            Destination = Path.Combine(_toBeDeleted, "old.var"),
        });
        var vm = Log();

        await vm.ReloadAsync();

        Assert.Equal("Older log: grouped by time; this may include more than one Apply. Remove entries on Pending if needed.", Assert.Single(vm.Applies).Note);
        vm.SelectedApply = vm.Applies[0];
        await WaitFor(() => vm.Preview is not null);
        Assert.Equal(AppliedRunViewModel.LegacyNote, vm.Preview!.Note);
    }

    [Fact]
    public async Task Without_undo_the_Applies_panel_is_hidden()
    {
        StageDelete("A.One.1.var");
        _queue.Apply(false);
        var vm = new LogSectionViewModel(_log.ReadAll);

        await vm.ReloadAsync();

        Assert.False(vm.HasUndo);
        Assert.False(vm.ShowApplies);
        Assert.False(vm.UndoLastCommand.CanExecute(null));
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class Bin : IRecycleBin
    {
        public void Send(string path) => File.Delete(path);
    }
}
