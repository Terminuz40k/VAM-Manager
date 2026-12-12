using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Pending;

public class PendingQueueTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _data;
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly FakeVam _vam = new();
    private readonly FakeRecycleBin _bin = new();
    private readonly ActionLog _log;

    public PendingQueueTests()
    {
        _data = _temp.Combine("VarManagerData");
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _log = new ActionLog(_data);
    }

    public void Dispose() => _temp.Dispose();

    // ---- stage & persistence ----

    [Fact]
    public void Staging_records_the_entry_and_a_snapshot_of_each_source()
    {
        var file = Write(_addon, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();

        var entry = queue.Stage("Archive", "Kestrel.Hana.3", [PendingStep.Copy(file, ArchivePath("Kestrel", "Kestrel.Hana.3.var"))]);

        var step = Assert.Single(entry.Steps);
        Assert.Equal(4, step.SourceSize);
        Assert.Equal(File.GetLastWriteTimeUtc(file), step.SourceModifiedUtc);
        Assert.Equal(1, queue.Count);
        Assert.True(File.Exists(Path.Combine(_data, PendingQueue.FileName)));
    }

    [Fact]
    public void Nothing_touches_the_disk_while_staging()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();

        queue.Stage("Disable", "a", [PendingStep.Recycle(file)]);

        Assert.True(File.Exists(file));
        Assert.Empty(_bin.Sent);
        Assert.Empty(_log.ReadAll().Entries);
    }

    [Fact]
    public void The_queue_survives_a_restart()
    {
        var file = Write(_addon, "a.var", "a");
        var first = Queue();
        var staged = first.Stage("Archive", "a", [PendingStep.Copy(file, ArchivePath("a.var"))], ["a warning"]);

        var second = Queue();

        var entry = Assert.Single(second.Entries);
        Assert.Equal(staged.Id, entry.Id);
        Assert.Equal("Archive", entry.Action);
        Assert.Equal(["a warning"], entry.Warnings);
        Assert.Equal(staged.Steps[0].SourceModifiedUtc, entry.Steps[0].SourceModifiedUtc);
        Assert.Equal(DataFileLoadStatus.Loaded, second.LoadStatus);
    }

    [Fact]
    public void Remove_RemoveAction_and_Clear_are_saved()
    {
        var a = Write(_addon, "a.var", "a");
        var b = Write(_addon, "b.var", "b");
        var c = Write(_addon, "c.var", "c");
        var queue = Queue();
        var ea = queue.Stage("Archive", "a", [PendingStep.Copy(a, ArchivePath("a.var"))]);
        queue.Stage("Disable", "b", [PendingStep.Recycle(b)]);
        queue.Stage("Disable", "c", [PendingStep.Recycle(c)]);
        var changes = 0;
        queue.Changed += (_, _) => changes++;

        queue.Remove(ea.Id);
        Assert.Equal(["b", "c"], Queue().Entries.Select(e => e.Title));

        queue.RemoveAction("Disable");
        Assert.Empty(Queue().Entries);
        Assert.Equal(2, changes);
    }

    // ---- dry-run ----

    [Fact]
    public void Dry_run_changes_nothing_and_summarizes_the_queue()
    {
        var hana = Write(_inbox, "Kestrel.Hana.3.var", new string('h', 100));
        var noor = Write(_addon, "Velvetbox.Noor.2.var", new string('n', 40));
        var noorArchived = Write(Path.Combine(_archive, "Velvetbox"), "Velvetbox.Noor.2.var", new string('n', 40));
        var lights = Write(_addon, "Velvetbox.Studio_Lights.11.var", new string('l', 30));
        var queue = Queue();
        queue.Stage("Import from inbox", "Kestrel.Hana.3",
        [
            PendingStep.Copy(hana, ArchivePath("Kestrel", "Kestrel.Hana.3.var")),
            PendingStep.Copy(hana, Path.Combine(_addon, "Kestrel.Hana.3.var")),
            PendingStep.Recycle(hana),
        ]);
        queue.Stage("Disable", "Velvetbox.Noor.2", [PendingStep.Delete(noor, noorArchived)]);
        queue.Stage("Disable", "Velvetbox.Studio_Lights.11",
        [
            PendingStep.Copy(lights, ArchivePath("Velvetbox", "Velvetbox.Studio_Lights.11.var")),
            PendingStep.Delete(lights, ArchivePath("Velvetbox", "Velvetbox.Studio_Lights.11.var")),
        ]);
        var before = Snapshot();

        var report = queue.DryRun();

        Assert.True(report.DryRun);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.WouldRun, e.Status));
        Assert.Equal(before, Snapshot());
        Assert.Equal(3, queue.Count);
        Assert.Equal(3, report.Copies);
        Assert.Equal(2, report.DeletionsBackedByArchive);
        Assert.Equal(1, report.ToRecycleBin);
        Assert.Equal(100 - 40 - 30, report.Space.AddonPackages);
        Assert.Equal(100 + 30, report.Space.Archive);
        Assert.Equal(-100, report.Space.Inbox);
    }

    [Fact]
    public void Dry_runs_are_written_to_the_action_log_as_dry_runs()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();
        queue.Stage("Archive", "a", [PendingStep.Copy(file, ArchivePath("a.var"))]);

        queue.DryRun();

        var e = Assert.Single(_log.ReadAll().Entries);
        Assert.True(e.DryRun);
    }

    // ---- apply ----

    [Fact]
    public void Apply_runs_the_entries_logs_them_and_removes_them_from_the_queue()
    {
        var hana = Write(_inbox, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();
        queue.Stage("Import from inbox", "Kestrel.Hana.3",
        [
            PendingStep.Copy(hana, ArchivePath("Kestrel", "Kestrel.Hana.3.var")),
            PendingStep.Copy(hana, Path.Combine(_addon, "Kestrel.Hana.3.var")),
            PendingStep.Recycle(hana),
        ]);
        var progress = new List<QueueProgress>();

        var report = queue.Apply(allowWhileVamRunning: false, new SyncProgress(progress));

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.True(File.Exists(ArchivePath("Kestrel", "Kestrel.Hana.3.var")));
        Assert.True(File.Exists(Path.Combine(_addon, "Kestrel.Hana.3.var")));
        Assert.Equal([hana], _bin.Sent);
        Assert.Equal(0, queue.Count);
        Assert.Empty(Queue().Entries);
        Assert.Equal(3, _log.ReadAll().Entries.Count);
        Assert.Equal(1, progress[^1].Done);
    }

    [Fact]
    public void A_file_that_changed_since_staging_is_skipped_and_kept_in_the_queue()
    {
        var file = Write(_addon, "a.var", "a");
        var other = Write(_addon, "b.var", "b");
        var queue = Queue();
        queue.Stage("Disable", "a", [PendingStep.Recycle(file)]);
        queue.Stage("Disable", "b", [PendingStep.Recycle(other)]);
        File.WriteAllText(file, "a, but re-uploaded");

        var report = queue.Apply(allowWhileVamRunning: false);

        var skipped = report.Entries.Single(e => e.Entry.Title == "a");
        Assert.Equal(EntryRunStatus.Skipped, skipped.Status);
        Assert.Equal(PendingQueue.ChangedSinceStaging, skipped.Reason);
        Assert.Equal(1, report.ChangedSinceStaging);
        Assert.True(File.Exists(file));
        Assert.Equal(EntryRunStatus.Done, report.Entries.Single(e => e.Entry.Title == "b").Status);
        Assert.Equal(["a"], queue.Entries.Select(e => e.Title));
    }

    [Fact]
    public void A_file_whose_mtime_changed_is_skipped()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();
        queue.Stage("Disable", "a", [PendingStep.Recycle(file)]);
        File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddMinutes(5));

        Assert.Equal(EntryRunStatus.Skipped, Assert.Single(queue.Apply(false).Entries).Status);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void A_vanished_file_is_skipped_and_reported()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();
        queue.Stage("Archive", "a", [PendingStep.Copy(file, ArchivePath("a.var"))]);
        File.Delete(file);

        var result = Assert.Single(queue.Apply(false).Entries);

        Assert.Equal(EntryRunStatus.Skipped, result.Status);
        Assert.False(File.Exists(ArchivePath("a.var")));
    }

    [Fact]
    public void A_failed_step_stops_its_entry_and_keeps_it_queued()
    {
        var file = Write(_addon, "a.var", "a");
        Write(_archive, "a.var", "different file already archived");
        var queue = Queue();
        queue.Stage("Disable", "a",
        [
            PendingStep.Copy(file, ArchivePath("a.var")),
            PendingStep.Delete(file, ArchivePath("a.var")),
        ]);

        var result = Assert.Single(queue.Apply(false).Entries);

        Assert.Equal(EntryRunStatus.Failed, result.Status);
        Assert.Single(result.Steps);
        Assert.True(File.Exists(file));
        Assert.Equal(1, queue.Count);
    }

    // ---- VaM running ----

    [Fact]
    public void Apply_is_blocked_while_VaM_runs()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();
        queue.Stage("Disable", "a", [PendingStep.Recycle(file)]);
        _vam.Running = true;

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.True(report.BlockedByVam);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Blocked, e.Status));
        Assert.True(File.Exists(file));
        Assert.Empty(_log.ReadAll().Entries);
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void Apply_runs_while_VaM_runs_when_overridden()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();
        queue.Stage("Disable", "a", [PendingStep.Recycle(file)]);
        _vam.Running = true;

        var report = queue.Apply(allowWhileVamRunning: true);

        Assert.False(report.BlockedByVam);
        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
    }

    [Fact]
    public void A_running_VaM_does_not_block_a_queue_that_stays_out_of_AddonPackages()
    {
        var file = Write(_inbox, "a.var", "a");
        var queue = Queue();
        queue.Stage("Archive only", "a", [PendingStep.Copy(file, ArchivePath("a.var"))]);
        _vam.Running = true;

        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(false).Entries).Status);
    }

    [Fact]
    public void Moving_a_loose_file_out_of_Custom_or_Saves_is_blocked_while_VaM_runs()
    {
        var vamRoot = _temp.Combine("VaM");
        var scene = Write(Directory.CreateDirectory(Path.Combine(vamRoot, "Saves", "scene", "Alice")).FullName, "Beach.json", "{}");
        var skin = Write(Directory.CreateDirectory(Path.Combine(vamRoot, "Custom", "Atom", "Person", "Textures", "Alice")).FullName, "faceD.png", "png");
        var queue = Queue(vamRoot);
        queue.Stage("Archive loose originals", "scene", [PendingStep.Move(scene, ArchivePath("Alice", "_loose", "Beach.json"))]);
        _vam.Running = true;

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.True(report.BlockedByVam);
        Assert.True(File.Exists(scene));
        Assert.Equal(1, queue.Count);
        // FileOps checks it too, for any caller that doesn't go through Apply's check.
        var fileOps = new FileOps(() => new FileOpsLocations(_addon, _archive, vamRoot), _vam, _bin);
        Assert.Equal(FileOpOutcome.Blocked, fileOps.Move(skin, ArchivePath("faceD.png"), new FileOpOptions()).Outcome);
        Assert.Equal(FileOpOutcome.Blocked, fileOps.Delete(skin, null, new FileOpOptions()).Outcome);
        Assert.True(File.Exists(skin));

        _vam.Running = false;
        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(false).Entries).Status);
        Assert.False(File.Exists(scene));
    }

    [Fact]
    public void Writing_a_new_loose_file_into_Custom_is_not_blocked_while_VaM_runs()
    {
        var vamRoot = _temp.Combine("VaM");
        var source = Write(_inbox, "faceD.png", "png");
        var destination = Path.Combine(vamRoot, "Custom", "Atom", "Person", "Textures", "Alice", "faceD.png");
        var queue = Queue(vamRoot);
        queue.Stage("Copy", "skin", [PendingStep.Copy(source, destination)]);
        _vam.Running = true;

        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(false).Entries).Status);
        Assert.True(File.Exists(destination));
    }

    // ---- conflicts ----

    [Fact]
    public void Removing_a_file_another_entry_restores_is_flagged_on_both()
    {
        var installed = Write(_addon, "a.var", "a");
        var archived = Write(_archive, "a.var", "a");
        var queue = Queue();

        var disable = queue.Stage("Disable", "a", [PendingStep.Delete(installed, archived)]);
        var restore = queue.Stage("Restore", "a (again)", [PendingStep.Copy(archived, installed)]);

        Assert.StartsWith(PendingQueue.ConflictPrefix, queue.ConflictFor(disable.Id));
        Assert.StartsWith(PendingQueue.ConflictPrefix, queue.ConflictFor(restore.Id));
    }

    [Fact]
    public void Two_entries_writing_the_same_destination_conflict()
    {
        var a = Write(_inbox, "a.var", "a");
        var b = Write(_addon, "a.var", "a");
        var queue = Queue();

        var first = queue.Stage("Archive only", "inbox copy", [PendingStep.Copy(a, ArchivePath("a.var"))]);
        queue.Stage("Archive", "installed copy", [PendingStep.Copy(b, ArchivePath("a.var"))]);

        Assert.NotNull(queue.ConflictFor(first.Id));
    }

    [Fact]
    public void Conflicting_entries_are_skipped_on_apply_and_clear_once_one_is_removed()
    {
        var installed = Write(_addon, "a.var", "a");
        var archived = Write(_archive, "a.var", "a");
        var queue = Queue();
        var disable = queue.Stage("Disable", "a", [PendingStep.Delete(installed, archived)]);
        var recycle = queue.Stage("Remove duplicate", "a", [PendingStep.Recycle(installed)]);

        var report = queue.Apply(false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Skipped, e.Status));
        Assert.Equal(2, report.Conflicts);
        Assert.True(File.Exists(installed));

        queue.Remove(recycle.Id);

        Assert.Null(queue.ConflictFor(disable.Id));
        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(false).Entries).Status);
    }

    [Fact]
    public void Unrelated_entries_do_not_conflict()
    {
        var a = Write(_addon, "a.var", "a");
        var b = Write(_addon, "b.var", "b");
        var queue = Queue();

        var ea = queue.Stage("Disable", "a", [PendingStep.Recycle(a)]);
        var eb = queue.Stage("Disable", "b", [PendingStep.Recycle(b)]);

        Assert.Null(queue.ConflictFor(ea.Id));
        Assert.Null(queue.ConflictFor(eb.Id));
    }

    [Fact]
    public void StageMany_adds_every_entry_with_one_save_and_one_notification()
    {
        var a = Write(_addon, "a.var", "a");
        var b = Write(_addon, "b.var", "bb");
        var queue = Queue();
        var changed = 0;
        queue.Changed += (_, _) => changed++;

        var added = queue.StageMany(
        [
            new PendingStaging("Disable", "a", [PendingStep.Recycle(a)], ["careful"], "Group"),
            new PendingStaging("Archive", "b", [PendingStep.Copy(b, ArchivePath("b.var"))]),
        ]);

        Assert.Equal(2, added.Count);
        Assert.Equal(1, changed);
        Assert.Equal(["careful"], added[0].Warnings);
        Assert.Equal("Group", added[0].Group);
        Assert.Equal(2, added[1].Steps[0].SourceSize);
        Assert.Equal(added.Select(e => e.Id), Queue().Entries.Select(e => e.Id));
    }

    [Fact]
    public void StageMany_adds_nothing_when_an_entry_has_no_steps()
    {
        var a = Write(_addon, "a.var", "a");
        var queue = Queue();

        Assert.Throws<ArgumentException>(() => queue.StageMany(
        [
            new PendingStaging("Disable", "a", [PendingStep.Recycle(a)]),
            new PendingStaging("Disable", "empty", []),
        ]));

        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Indexed_conflicts_match_comparing_every_pair()
    {
        string A(string name) => Path.Combine(_addon, name);
        string R(string name) => ArchivePath(name);
        var queue = Queue();
        queue.StageMany(
        [
            new PendingStaging("Disable", "e0", [PendingStep.Delete(A("a.var"), R("a.var"))]),
            new PendingStaging("Restore", "e1", [PendingStep.Copy(R("a.var"), A("a.var"))]),
            new PendingStaging("Remove", "e2", [PendingStep.Recycle(A("A.VAR"))]),
            new PendingStaging("Archive", "e3", [PendingStep.Copy(A("b.var"), R("b.var"))]),
            new PendingStaging("Archive only", "e4", [PendingStep.Copy(Path.Combine(_inbox, "b.var"), R("b.var"))]),
            new PendingStaging("Unrelated", "e5", [PendingStep.Recycle(A("c.var"))]),
            new PendingStaging("Sort", "e6", [PendingStep.Move(A("d.var"), A(Path.Combine("Hair", "d.var")))]),
            new PendingStaging("Extract", "e7", [PendingStep.Extract(A("d.var"), "x.json", Path.Combine(_temp.Path, "x.json"))]),
            new PendingStaging("Two steps", "e8", [PendingStep.Copy(A("e.var"), R("e.var")), PendingStep.Delete(A("e.var"), R("e.var"))]),
            new PendingStaging("Reads", "e9", [PendingStep.Copy(A("e.var"), Path.Combine(_temp.Path, "e.var"))]),
            new PendingStaging("Self only", "e10", [PendingStep.Copy(A("f.var"), R("f.var")), PendingStep.Delete(A("f.var"), R("f.var"))]),
            // Deleting against an archive copy that a sort moves away: only the archive copy links them.
            new PendingStaging("Disable", "e11", [PendingStep.Delete(A("g.var"), R(Path.Combine("misc", "g.var")))]),
            new PendingStaging("Sort", "e12", [PendingStep.Move(R(Path.Combine("misc", "g.var")), R(Path.Combine("A", "g.var")))]),
        ]);

        var expected = PairwiseConflicts(queue.Entries);
        foreach (var entry in queue.Entries)
            Assert.Equal(expected.GetValueOrDefault(entry.Id), queue.ConflictFor(entry.Id));
        Assert.Equal(11, expected.Count); // e0 to e4, e6 to e9, e11 and e12; e5 and e10 stand alone
        Assert.NotNull(queue.ConflictFor(queue.Entries[11].Id));
        Assert.NotNull(queue.ConflictFor(queue.Entries[12].Id));
    }

    /// <summary>The conflict rule as every pair was compared before the paths were indexed.</summary>
    private static Dictionary<Guid, string> PairwiseConflicts(IReadOnlyList<PendingEntry> entries)
    {
        static HashSet<string> Touched(PendingEntry e) =>
            e.Steps.SelectMany(s => new[] { s.Source, s.Destination, s.ArchiveCopy }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        static string? Overlap(PendingEntry a, PendingEntry b)
        {
            var aTouches = Touched(a);
            var bTouches = Touched(b);
            var hit = a.Steps.Where(s => s.RemovesSource).Select(s => s.Source).FirstOrDefault(bTouches.Contains)
                ?? b.Steps.Where(s => s.RemovesSource).Select(s => s.Source).FirstOrDefault(aTouches.Contains);
            if (hit is not null)
                return hit;
            var aWrites = a.Steps.Select(s => s.Destination).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            return b.Steps.Select(s => s.Destination).OfType<string>().FirstOrDefault(aWrites.Contains);
        }

        var conflicts = new Dictionary<Guid, string>();
        for (var i = 0; i < entries.Count; i++)
        {
            for (var j = i + 1; j < entries.Count; j++)
            {
                var a = entries[i];
                var b = entries[j];
                if (Overlap(a, b) is { } path)
                {
                    conflicts.TryAdd(a.Id, $"{PendingQueue.ConflictPrefix} \"{b.Title}\" ({b.Action}) over {Path.GetFileName(path)}. Remove one of them.");
                    conflicts.TryAdd(b.Id, $"{PendingQueue.ConflictPrefix} \"{a.Title}\" ({a.Action}) over {Path.GetFileName(path)}. Remove one of them.");
                }
            }
        }
        return conflicts;
    }

    // ---- cancel ----

    [Fact]
    public void Cancelling_stops_before_the_next_entry()
    {
        var a = Write(_addon, "a.var", "a");
        var b = Write(_addon, "b.var", "b");
        var queue = Queue();
        queue.Stage("Disable", "a", [PendingStep.Recycle(a)]);
        queue.Stage("Disable", "b", [PendingStep.Recycle(b)]);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress([], p => { if (p.Done == 1) cts.Cancel(); });

        var report = queue.Apply(false, progress, cts.Token);

        Assert.True(report.Cancelled);
        Assert.Equal([EntryRunStatus.Done, EntryRunStatus.NotStarted], report.Entries.Select(e => e.Status));
        Assert.True(File.Exists(b));
        Assert.Equal(["b"], queue.Entries.Select(e => e.Title));
    }

    // ---- helpers ----

    // ---- changes while an Apply runs (D17-6) ----

    [Fact]
    public async Task Entries_staged_while_an_Apply_runs_are_kept_in_memory_and_in_the_file()
    {
        for (var round = 0; round < 25; round++)
        {
            var queue = Queue();
            queue.Clear();
            for (var i = 0; i < 6; i++)
                queue.Stage("Archive", "first", [PendingStep.Copy(Write(_addon, $"a{round}.{i}.var", "a"), ArchivePath($"a{round}.{i}.var"))]);
            var late = Enumerable.Range(0, 12).Select(i => Write(_addon, $"late{round}.{i}.var", "late")).ToList();

            using var start = new Barrier(3);
            var apply = Task.Run(() =>
            {
                start.SignalAndWait();
                return queue.Apply(allowWhileVamRunning: false);
            });
            Task<List<Guid>> StageHalf(int half) => Task.Run(() =>
            {
                start.SignalAndWait();
                return late.Where((_, i) => i % 2 == half).Select(f => queue.Stage("Late", "late", [PendingStep.Recycle(f)]).Id).ToList();
            });
            var halves = await Task.WhenAll(StageHalf(0), StageHalf(1));
            var report = await apply;

            Assert.Null(report.SaveError);
            // An Apply that started late runs some of the late ones too; everything else is still queued, once.
            var ran = report.Entries.Where(e => e.Status == EntryRunStatus.Done).Select(e => e.Entry.Id).ToHashSet();
            var expected = halves.SelectMany(h => h).Where(id => !ran.Contains(id)).Order().ToList();
            Assert.Equal(expected, queue.Entries.Select(e => e.Id).Order());
            Assert.Equal(queue.Entries.Select(e => e.Id), Queue().Entries.Select(e => e.Id));
        }
    }

    [Fact]
    public void Changed_is_raised_outside_the_lock_so_another_thread_can_stage_meanwhile()
    {
        var queue = Queue();
        var file = Write(_addon, "a.var", "a");
        var finished = false;
        var first = true;
        queue.Changed += (_, _) =>
        {
            if (!first)
                return;
            first = false;
            // As the UI thread staging while the handler of an Apply's change runs; inside the lock this waits forever.
            var other = new Thread(() => queue.Stage("Second", "b", [PendingStep.Recycle(file)])) { IsBackground = true };
            other.Start();
            finished = other.Join(TimeSpan.FromSeconds(30));
        };

        queue.Stage("First", "a", [PendingStep.Recycle(file)]);

        Assert.True(finished);
        Assert.Equal(["First", "Second"], Queue().Entries.Select(e => e.Action));
    }

    [Fact]
    public void An_Apply_that_cannot_save_the_queue_still_reports_what_it_did()
    {
        var queue = Queue();
        queue.Stage("Archive", "a", [PendingStep.Copy(Write(_addon, "a.var", "a"), ArchivePath("a.var"))]);
        QueueRunReport report;
        using (new FileStream(Path.Combine(_data, PendingQueue.FileName + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            report = queue.Apply(allowWhileVamRunning: false);

            // A change that can't be saved isn't made.
            Assert.ThrowsAny<IOException>(() => queue.Stage("Archive", "b", [PendingStep.Recycle(Write(_addon, "b.var", "b"))]));
        }

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.NotNull(report.SaveError);
        Assert.Equal(0, queue.Count);
    }

    private PendingQueue Queue(string? vamRoot = null) =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive, vamRoot), _vam, _bin), _log),
            _vam,
            () => new QueueLocations(_addon, _archive, _inbox, VamRoot: vamRoot));

    private string ArchivePath(params string[] parts) => Path.Combine([_archive, .. parts]);

    private static string Write(string folder, string name, string content)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private Dictionary<string, string> Snapshot() =>
        new[] { _addon, _archive, _inbox }
            .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
            .ToDictionary(f => f, File.ReadAllText);

    private sealed class SyncProgress(List<QueueProgress> sink, Action<QueueProgress>? onReport = null) : IProgress<QueueProgress>
    {
        public void Report(QueueProgress value)
        {
            sink.Add(value);
            onReport?.Invoke(value);
        }
    }

    private sealed class FakeVam : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }

    private sealed class FakeRecycleBin : IRecycleBin
    {
        public List<string> Sent { get; } = [];

        public void Send(string path)
        {
            Sent.Add(path);
            File.Delete(path);
        }
    }
}
