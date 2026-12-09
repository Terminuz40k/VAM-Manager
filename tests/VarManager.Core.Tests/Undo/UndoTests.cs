using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Undo;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Undo;

/// <summary>D18-1: undoing an earlier Apply from the action log and the archive copies, through the queue.</summary>
public class UndoTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _data;
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly string _toBeDeleted;
    private readonly FakeVam _vam = new();
    private readonly FakeRecycleBin _bin = new();
    private readonly ActionLog _log;

    public UndoTests()
    {
        _data = _temp.Combine("VarManagerData");
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _toBeDeleted = Directory.CreateDirectory(_temp.Combine("To be deleted")).FullName;
        _log = new ActionLog(_data);
    }

    public void Dispose() => _temp.Dispose();

    // ---- the log ----

    [Fact]
    public void Apply_logs_its_id_the_entry_and_the_resulting_files_date()
    {
        var file = Write(_addon, "Kestrel.Hana.1.var", "hana");
        var queue = Queue();
        var entry = queue.Stage("Delete", "Delete Kestrel.Hana.1", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var"))]);

        var report = queue.Apply(false);

        var line = Assert.Single(_log.ReadAll().Entries);
        Assert.Equal(report.ApplyId, line.ApplyId);
        Assert.Equal(entry.Id, line.EntryId);
        Assert.Equal("Delete", line.EntryAction);
        Assert.Equal("Delete Kestrel.Hana.1", line.EntryTitle);
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var")), line.ModifiedUtc);
        var run = Assert.Single(ApplyHistory.From(_log.ReadAll().Entries));
        Assert.Equal(report.ApplyId, run.ApplyId);
        Assert.Equal("Delete", run.Describe());
    }

    [Fact]
    public void Dry_runs_are_not_listed_as_applies()
    {
        var file = Write(_addon, "a.var", "a");
        var queue = Queue();
        queue.Stage("Delete", "Delete a", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "a.var"))]);

        queue.DryRun();

        Assert.NotEmpty(_log.ReadAll().Entries);
        Assert.Empty(ApplyHistory.From(_log.ReadAll().Entries));
    }

    // ---- each reversible action ----

    [Fact]
    public void A_move_to_To_be_deleted_is_moved_back()
    {
        var file = Write(Path.Combine(_addon, "Looks"), "Kestrel.Hana.1.var", "hana");
        var moved = Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var");
        Applied(("Delete", "Delete Kestrel.Hana.1", [PendingStep.Move(file, moved)]));

        var plan = UndoLast();

        Assert.Empty(plan.Skipped);
        Assert.Empty(plan.NotReversible);
        var undo = Assert.Single(plan.Entries);
        Assert.Equal("Undo Delete Kestrel.Hana.1", undo.Title);
        Assert.Equal(PendingStepKind.Move, Assert.Single(undo.Steps).Kind);
        StageAndApply(plan);
        Assert.Equal("hana", File.ReadAllText(file));
        Assert.False(File.Exists(moved));
    }

    [Fact]
    public void An_archive_sort_move_is_moved_back_leaving_one_copy()
    {
        var original = Write(Path.Combine(_archive, "misc"), "Kestrel.Hana.1.var", "hana");
        var sorted = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Applied(("Sort", "Sort Kestrel.Hana.1", [PendingStep.Move(original, sorted)]));
        Assert.False(File.Exists(original));

        var plan = UndoLast();

        Assert.Empty(plan.NotReversible);
        var step = Assert.Single(Assert.Single(plan.Entries).Steps);
        Assert.Equal(PendingStepKind.Move, step.Kind);
        StageAndApply(plan);
        Assert.Equal("hana", File.ReadAllText(original));
        Assert.False(File.Exists(sorted));
        Assert.Equal([original], Directory.GetFiles(_archive, "*.var", SearchOption.AllDirectories));
    }

    [Fact]
    public void An_AddonPackages_sort_move_is_moved_back()
    {
        var original = Write(_addon, "Kestrel.Bob.1.var", "bob");
        var sorted = Path.Combine(_addon, "Hair", "Kestrel", "Kestrel.Bob.1.var");
        Applied(("Sort", "Sort Kestrel.Bob.1", [PendingStep.Move(original, sorted)]));

        var plan = UndoLast();

        Assert.Empty(plan.NotReversible);
        Assert.Equal(PendingStepKind.Move, Assert.Single(Assert.Single(plan.Entries).Steps).Kind);
        StageAndApply(plan);
        Assert.Equal("bob", File.ReadAllText(original));
        Assert.False(File.Exists(sorted));
    }

    [Fact]
    public void A_move_inside_the_archive_that_breaks_the_sort_rules_holds_back_the_rest_of_its_entry()
    {
        var installed = Path.Combine(_addon, "Kestrel.Bob.1.var");
        var deleted = Write(_toBeDeleted, "Kestrel.Bob.1.var", "bob");
        var moved = Write(Path.Combine(_archive, "Kestrel"), "Kestrel.Hana.1.var", "hana");
        var applyId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        var when = DateTimeOffset.Now;
        _log.Append(Legacy(when, FileOpKind.Move, installed, deleted, "bob") with { ApplyId = applyId, EntryId = entryId, EntryTitle = "Two steps", ModifiedUtc = File.GetLastWriteTimeUtc(deleted) });
        _log.Append(Legacy(when, FileOpKind.Move, Path.Combine(_archive, "misc", "Kestrel.Hana.2.var"), moved, "hana") with { ApplyId = applyId, EntryId = entryId, EntryTitle = "Two steps", ModifiedUtc = File.GetLastWriteTimeUtc(moved) });

        var plan = UndoLast();

        Assert.Empty(plan.Entries);
        Assert.Equal(2, plan.NotReversible.Count);
        Assert.Contains(plan.NotReversible, l => l.Text.Contains("append-only"));
        Assert.Contains(plan.NotReversible, l => l.Text.Contains("undone whole or not at all"));
    }

    [Theory]
    [InlineData("into reuploads")]
    [InlineData("other name")]
    [InlineData("case changed")]
    [InlineData("not a package")]
    public void A_move_inside_the_archive_that_breaks_the_sort_rules_is_not_reversed(string kind)
    {
        // Such a move never passes the file safety layer; a log line for one is not undone, neither by a
        // move nor by a copy that would leave two copies in the archive.
        var (source, moved) = kind switch
        {
            "into reuploads" => (Path.Combine(_archive, "Kestrel", "_reuploads", "2026-01-02", "Kestrel.Hana.1.var"), Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")),
            "other name" => (Path.Combine(_archive, "misc", "Kestrel.Hana.2.var"), Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")),
            "case changed" => (Path.Combine(_archive, "misc", "kestrel.hana.1.var"), Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")),
            _ => (Path.Combine(_archive, "misc", "notes.txt"), Path.Combine(_archive, "Kestrel", "notes.txt")),
        };
        Write(Path.GetDirectoryName(moved)!, Path.GetFileName(moved), "hana");
        _log.Append(Legacy(DateTimeOffset.Now, FileOpKind.Move, source, moved, "hana") with { ModifiedUtc = File.GetLastWriteTimeUtc(moved) });
        var archiveBefore = Snapshot(_archive);

        var plan = UndoLast();

        Assert.Empty(plan.Entries);
        Assert.Contains("append-only", Assert.Single(plan.NotReversible).Text);
        Assert.Equal(archiveBefore, Snapshot(_archive));
    }

    [Fact]
    public void An_archived_package_is_restored_to_its_folder_and_the_archive_is_untouched()
    {
        var file = Write(Path.Combine(_addon, "Looks"), "Kestrel.Hana.1.var", "hana");
        var copy = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Applied(("Disable", "Disable Kestrel.Hana.1", [PendingStep.Copy(file, copy), PendingStep.Delete(file, copy)]));
        Assert.False(File.Exists(file));
        var archiveBefore = Snapshot(_archive);

        var plan = UndoLast();

        var undo = Assert.Single(plan.Entries);
        var step = Assert.Single(undo.Steps);
        Assert.Equal(PendingStepKind.Copy, step.Kind);
        Assert.Equal(copy, step.Source);
        // The copy into the archive stays: listed, not undone.
        Assert.Contains("append-only", Assert.Single(plan.NotReversible).Text);
        StageAndApply(plan);
        Assert.Equal("hana", File.ReadAllText(file));
        Assert.Equal(archiveBefore, Snapshot(_archive));
    }

    [Fact]
    public void A_restore_from_the_archive_is_removed_again_against_its_archive_copy()
    {
        var copy = Write(Path.Combine(_archive, "Kestrel"), "Kestrel.Hana.1.var", "hana");
        var installed = Path.Combine(_addon, "Kestrel.Hana.1.var");
        Applied(("Enable", "Restore Kestrel.Hana.1", [PendingStep.Copy(copy, installed)]));
        var archiveBefore = Snapshot(_archive);

        var plan = UndoLast();

        var step = Assert.Single(Assert.Single(plan.Entries).Steps);
        Assert.Equal(PendingStepKind.Delete, step.Kind);
        Assert.Equal(copy, step.ArchiveCopy);
        var report = StageAndApply(plan);
        Assert.Equal(1, report.DeletionsBackedByArchive);
        Assert.False(File.Exists(installed));
        Assert.Empty(_bin.Sent);
        Assert.Equal(archiveBefore, Snapshot(_archive));
    }

    [Fact]
    public void A_move_into_the_archive_is_copied_back_and_the_archive_keeps_it()
    {
        var file = Write(_inbox, "Kestrel.Hana.1.var", "hana");
        var archived = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Applied(("Archive from inbox", "Archive Kestrel.Hana.1", [PendingStep.Move(file, archived)]));

        var plan = UndoLast();

        Assert.Equal(PendingStepKind.Copy, Assert.Single(Assert.Single(plan.Entries).Steps).Kind);
        StageAndApply(plan);
        Assert.Equal("hana", File.ReadAllText(file));
        Assert.Equal("hana", File.ReadAllText(archived));
    }

    [Fact]
    public void A_repacked_package_gets_its_archive_original_back()
    {
        var package = new VarBuilder("Kestrel", "Hana", 1).AddFile("Custom/extra.txt", "extra").Build(_addon);
        var original = File.ReadAllBytes(package);
        var copy = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Applied(("De-bloat", "De-bloat Kestrel.Hana.1",
            [PendingStep.Copy(package, copy), PendingStep.RepackWith(package, copy, new RepackSpec { RemoveEntries = ["Custom/extra.txt"] })]));
        Assert.NotEqual(original, File.ReadAllBytes(package));
        var repack = _log.ReadAll().Entries.Single(l => l.Action == FileOpKind.Replace && !l.DryRun);
        Assert.Equal(copy, repack.ArchiveCopy);

        var plan = UndoLast();

        var undo = Assert.Single(plan.Entries);
        Assert.Equal(PendingStepKind.RestoreOriginal, Assert.Single(undo.Steps).Kind);
        Assert.Contains("archive original", Assert.Single(undo.Warnings));
        StageAndApply(plan);
        Assert.Equal(original, File.ReadAllBytes(package));
        Assert.Equal(original, File.ReadAllBytes(copy));
    }

    [Fact]
    public void An_extracted_file_goes_to_the_Recycle_Bin()
    {
        var package = new VarBuilder("Kestrel", "Hana", 1).AddFile("Custom/Atom/Person/Morphs/female/Nose.vmi", "{}").Build(_addon);
        var extracted = _temp.Combine("VaM", "Custom", "Atom", "Person", "Morphs", "female", "Nose.vmi");
        Applied(("Extract", "Extract Nose.vmi", [PendingStep.Extract(package, "Custom/Atom/Person/Morphs/female/Nose.vmi", extracted)]));

        StageAndApply(UndoLast());

        Assert.False(File.Exists(extracted));
        Assert.Equal([extracted], _bin.Sent);
        Assert.True(File.Exists(package));
    }

    [Fact]
    public void An_inbox_switch_is_not_reversed_and_AddonPackages_stays_as_it_is()
    {
        // Inbox "replace the installed one": archive and delete the installed file, move the new one in.
        var installed = Write(_addon, "Kestrel.Hana.1.var", "old");
        var incoming = Write(_inbox, "Kestrel.Hana.1.var", "new!");
        var copy = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Applied(("Replace installed", "Replace Kestrel.Hana.1",
            [PendingStep.Copy(installed, copy), PendingStep.Delete(installed, copy), PendingStep.Move(incoming, installed)]));
        var addonBefore = Snapshot(_addon);

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains(plan.NotReversible, l => l.Text.Contains("out of AddonPackages"));
        Assert.Equal(0, UndoPlanner.Stage(Queue(), plan));
        Assert.Equal(addonBefore, Snapshot(_addon));
    }

    [Fact]
    public void An_inbox_import_is_not_reversed_and_AddonPackages_stays_as_it_is()
    {
        var incoming = Write(_inbox, "Kestrel.Hana.1.var", "hana");
        var installed = Path.Combine(_addon, "Kestrel.Hana.1.var");
        Applied(("Import from inbox", "Import Kestrel.Hana.1", [PendingStep.Move(incoming, installed)]));
        var addonBefore = Snapshot(_addon);

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains("would take a package out of AddonPackages", Assert.Single(plan.NotReversible).Text);
        Assert.Empty(plan.Skipped);
        Assert.Equal(0, UndoPlanner.Stage(Queue(), plan));
        Assert.Equal(addonBefore, Snapshot(_addon));
        Assert.False(File.Exists(incoming));
    }

    [Fact]
    public void A_move_out_of_Keep_into_AddonPackages_is_moved_back()
    {
        var keep = Directory.CreateDirectory(_temp.Combine("Keep")).FullName;
        var kept = Write(keep, "a.var", "a");
        var installed = Path.Combine(_addon, "a.var");
        Applied(("Install", "Install a", [PendingStep.Move(kept, installed)]));

        var plan = new UndoPlanner(() => new QueueLocations(_addon, _archive, _inbox, keep, _toBeDeleted)).Plan(ApplyHistory.From(_log.ReadAll().Entries)[0]);

        StageAndApply(plan);
        Assert.True(File.Exists(kept));
        Assert.False(File.Exists(installed));
    }

    // ---- what can't be reversed ----

    [Fact]
    public void The_Recycle_Bin_is_listed_as_not_reversible()
    {
        var file = Write(_inbox, "junk.var", "junk");
        var other = Write(_addon, "a.var", "a");
        Applied(("Recycle", "Recycle junk", [PendingStep.Recycle(file)]), ("Delete", "Delete a", [PendingStep.Move(other, Path.Combine(_toBeDeleted, "a.var"))]));

        var plan = UndoLast();

        Assert.Contains("Recycle Bin", Assert.Single(plan.NotReversible).Text);
        Assert.Equal("Undo Delete a", Assert.Single(plan.Entries).Title);
    }

    [Fact]
    public void An_Apply_with_nothing_reversible_offers_no_undo()
    {
        var file = Write(_inbox, "junk.var", "junk");
        Applied(("Recycle", "Recycle junk", [PendingStep.Recycle(file)]));

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Equal(0, UndoPlanner.Stage(Queue(), plan));
        Assert.StartsWith("Nothing in this Apply can be undone", UndoPlanner.Notice(plan, 0));
    }

    [Fact]
    public void A_restore_of_a_repack_is_not_reversible()
    {
        var package = new VarBuilder("Kestrel", "Hana", 1).AddFile("Custom/extra.txt", "extra").Build(_addon);
        var copy = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Applied(("De-bloat", "De-bloat", [PendingStep.Copy(package, copy), PendingStep.RepackWith(package, copy, new RepackSpec { RemoveEntries = ["Custom/extra.txt"] })]));
        Applied(("Restore original", "Restore original", [PendingStep.RestoreOriginal(package, copy)]));

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains("archive original already", Assert.Single(plan.NotReversible).Text);
    }

    // ---- changed since the Apply: skipped, never forced ----

    [Fact]
    public void A_file_changed_since_the_Apply_is_skipped_and_reported()
    {
        var file = Write(_addon, "a.var", "aaaa");
        var moved = Path.Combine(_toBeDeleted, "a.var");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, moved)]));
        File.WriteAllText(moved, "bbbb"); // same size, new content

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains("changed since the Apply", Assert.Single(plan.Skipped).Text);
        Assert.Equal("bbbb", File.ReadAllText(moved));
    }

    [Fact]
    public void Same_size_and_date_but_different_content_is_caught_by_the_hash()
    {
        var file = Write(_addon, "a.var", "aaaa");
        var moved = Path.Combine(_toBeDeleted, "a.var");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, moved)]));
        var date = File.GetLastWriteTimeUtc(moved);
        File.WriteAllText(moved, "bbbb");
        File.SetLastWriteTimeUtc(moved, date);

        Assert.Single(UndoLast().Skipped);
    }

    [Fact]
    public void A_change_after_staging_the_undo_is_skipped_on_Apply()
    {
        var file = Write(_addon, "a.var", "aaaa");
        var moved = Path.Combine(_toBeDeleted, "a.var");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, moved)]));
        var queue = Stage(UndoLast());
        var date = File.GetLastWriteTimeUtc(moved);
        File.WriteAllText(moved, "bbbb");
        File.SetLastWriteTimeUtc(moved, date);

        var result = Assert.Single(queue.Apply(false).Entries);

        Assert.Equal(EntryRunStatus.Skipped, result.Status);
        Assert.Equal(PendingQueue.ChangedSinceApply, result.Reason);
        Assert.Equal("bbbb", File.ReadAllText(moved));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_file_that_is_gone_is_skipped()
    {
        var copy = Write(Path.Combine(_archive, "Kestrel"), "Kestrel.Hana.1.var", "hana");
        var installed = Path.Combine(_addon, "Kestrel.Hana.1.var");
        Applied(("Enable", "Restore Kestrel.Hana.1", [PendingStep.Copy(copy, installed)]));
        File.Move(installed, Path.Combine(_addon, "renamed.var"));

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains("no longer at", Assert.Single(plan.Skipped).Text);
    }

    [Fact]
    public void Undo_never_overwrites_a_file_that_is_back_in_place()
    {
        var file = Write(_addon, "a.var", "aaaa");
        var moved = Path.Combine(_toBeDeleted, "a.var");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, moved)]));
        Write(_addon, "a.var", "new one");

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains("never overwritten", Assert.Single(plan.Skipped).Text);
        Assert.Equal("new one", File.ReadAllText(file));
    }

    [Fact]
    public void A_deleted_package_is_not_put_back_over_a_new_file()
    {
        var file = Write(_addon, "a.var", "aaaa");
        var copy = Path.Combine(_archive, "a.var");
        Applied(("Disable", "Disable a", [PendingStep.Copy(file, copy), PendingStep.Delete(file, copy)]));
        Write(_addon, "a.var", "new one");

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Contains("never overwritten", Assert.Single(plan.Skipped).Text);
    }

    [Fact]
    public void One_changed_file_holds_back_the_rest_of_its_entry()
    {
        var a = Write(_addon, "a.var", "aaaa");
        var b = Write(_addon, "b.var", "bbbb");
        Applied(("Delete", "Delete a and b", [PendingStep.Move(a, Path.Combine(_toBeDeleted, "a.var")), PendingStep.Move(b, Path.Combine(_toBeDeleted, "b.var"))]));
        File.WriteAllText(Path.Combine(_toBeDeleted, "b.var"), "edited");

        var plan = UndoLast();

        Assert.False(plan.CanUndo);
        Assert.Equal(2, plan.Skipped.Count);
    }

    [Fact]
    public void Two_Applies_in_the_same_second_get_their_own_undo_groups()
    {
        var a = Write(_addon, "a.var", "a");
        var b = Write(_addon, "b.var", "b");
        Applied(("Delete", "Delete a", [PendingStep.Move(a, Path.Combine(_toBeDeleted, "a.var"))]));
        Applied(("Delete", "Delete b", [PendingStep.Move(b, Path.Combine(_toBeDeleted, "b.var"))]));
        var history = ApplyHistory.From(_log.ReadAll().Entries);
        var queue = Queue();

        Assert.NotEqual(UndoPlanner.GroupFor(history[0]), UndoPlanner.GroupFor(history[1]));
        Assert.Equal(1, UndoPlanner.Stage(queue, Planner().Plan(history[0])));
        Assert.Equal(1, UndoPlanner.Stage(queue, Planner().Plan(history[1])));
        Assert.Equal(2, queue.Count);
    }

    [Fact]
    public void Undoing_twice_finds_nothing_left_to_undo()
    {
        var file = Write(_addon, "a.var", "aaaa");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "a.var"))]));
        var history = ApplyHistory.From(_log.ReadAll().Entries);
        var first = history[0];
        StageAndApply(Planner().Plan(first));

        var again = Planner().Plan(first);

        Assert.False(again.CanUndo);
        Assert.Single(again.Skipped);
    }

    [Fact]
    public void Staging_the_same_undo_twice_adds_it_once()
    {
        var file = Write(_addon, "a.var", "aaaa");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "a.var"))]));
        var plan = UndoLast();
        var queue = Queue();

        Assert.Equal(1, UndoPlanner.Stage(queue, plan));
        Assert.Equal(0, UndoPlanner.Stage(queue, plan));
        Assert.Equal(1, queue.Count);
        Assert.Equal(plan.Group, queue.Entries[0].Group);
        Assert.StartsWith("The undo of this Apply is in the Pending queue already", UndoPlanner.Notice(plan, 0));
    }

    [Fact]
    public void Undo_is_blocked_while_VaM_runs()
    {
        var file = Write(_addon, "a.var", "aaaa");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "a.var"))]));
        var queue = Stage(UndoLast());
        _vam.Running = true;

        var report = queue.Apply(false);

        Assert.True(report.BlockedByVam);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Tags_and_notes_are_not_touched()
    {
        var user = new UserStore(_data);
        user.Load();
        user.AddTag(["Kestrel.Hana"], "blonde");
        var userFile = Directory.GetFiles(_data, "user.json").Single();
        var before = File.ReadAllBytes(userFile);
        var file = Write(_addon, "Kestrel.Hana.1.var", "hana");
        Applied(("Delete", "Delete Kestrel.Hana.1", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var"))]));

        StageAndApply(UndoLast());

        Assert.Equal(before, File.ReadAllBytes(userFile));
    }

    [Fact]
    public void Only_the_chosen_Apply_is_undone()
    {
        var a = Write(_addon, "a.var", "a");
        var b = Write(_addon, "b.var", "b");
        Applied(("Delete", "Delete a", [PendingStep.Move(a, Path.Combine(_toBeDeleted, "a.var"))]));
        Applied(("Delete", "Delete b", [PendingStep.Move(b, Path.Combine(_toBeDeleted, "b.var"))]));

        var history = ApplyHistory.From(_log.ReadAll().Entries);

        Assert.Equal(2, history.Count);
        Assert.Equal("Undo Delete b", Assert.Single(Planner().Plan(history[0]).Entries).Title);
        StageAndApply(Planner().Plan(history[1]));
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(b));
    }

    // ---- older log lines (no Apply id) ----

    [Fact]
    public void Older_lines_are_grouped_by_time_and_still_undoable()
    {
        var t = new DateTimeOffset(2026, 11, 2, 16, 0, 0, TimeSpan.Zero);
        var moved = Write(_toBeDeleted, "a.var", "aaaa");
        var original = Path.Combine(_addon, "a.var");
        var old = Write(_toBeDeleted, "old.var", "old");
        // As 0.9.x wrote them: no Apply id, no entry, no modified time.
        _log.Append(Legacy(t, FileOpKind.Move, Path.Combine(_addon, "old.var"), old, "old"));
        _log.Append(Legacy(t.AddMinutes(20), FileOpKind.Move, original, moved, "aaaa", dryRun: true));
        _log.Append(Legacy(t.AddMinutes(21), FileOpKind.Move, original, moved, "aaaa"));
        _log.Append(Legacy(t.AddMinutes(22), FileOpKind.Recycle, Path.Combine(_inbox, "x.var"), null, "xx"));

        var history = ApplyHistory.From(_log.ReadAll().Entries);

        Assert.Equal(2, history.Count);
        Assert.All(history, r => Assert.True(r.Legacy));
        Assert.Equal(2, history[0].Lines.Count);
        Assert.Equal("Move, Recycle Bin", history[0].Describe());
        var plan = Planner().Plan(history[0]);
        Assert.Equal("Undo Move a.var", Assert.Single(plan.Entries).Title);
        Assert.Single(plan.NotReversible);
        StageAndApply(plan);
        Assert.Equal("aaaa", File.ReadAllText(original));
    }

    [Fact]
    public void An_older_multi_step_change_is_listed_as_not_reversible()
    {
        var t = DateTimeOffset.Now;
        var installed = Write(_addon, "Kestrel.Hana.1.var", "new!");
        var copy = Write(Path.Combine(_archive, "Kestrel"), "Kestrel.Hana.1.var", "old");
        var incoming = Path.Combine(_inbox, "Kestrel.Hana.1.var");
        // An inbox switch as 0.9.x logged it: three lines, nothing saying they belong together.
        _log.Append(Legacy(t, FileOpKind.Copy, installed, copy, "old"));
        _log.Append(Legacy(t, FileOpKind.Delete, installed, copy, "old"));
        _log.Append(Legacy(t, FileOpKind.Move, incoming, installed, "new!"));

        var plan = Planner().Plan(ApplyHistory.From(_log.ReadAll().Entries)[0]);

        Assert.False(plan.CanUndo);
        Assert.Equal(3, plan.NotReversible.Count);
        Assert.All(plan.NotReversible, l => Assert.Equal(UndoPlanner.MultiStepLegacy, l.Text));
    }

    [Fact]
    public void An_older_repack_line_finds_its_archive_original_through_the_resolver()
    {
        var package = new VarBuilder("Kestrel", "Hana", 1).AddFile("Custom/extra.txt", "extra").Build(_addon);
        var original = File.ReadAllBytes(package);
        var copy = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(package, copy);
        new FileOps(() => new FileOpsLocations(_addon, _archive), _vam, _bin)
            .Replace(package, temp => VarRepackerCopyWithout(package, temp, "Custom/extra.txt"), null, FileOpOptions.Default);
        _log.Append(Legacy(DateTimeOffset.Now, FileOpKind.Replace, package, package, null) with { Sha256 = FileHash.Sha256(package), Size = new FileInfo(package).Length });
        var run = ApplyHistory.From(_log.ReadAll().Entries)[0];

        Assert.False(Planner().Plan(run).CanUndo); // no archive original named, none found
        var plan = new UndoPlanner(QueueLocations, archiveOriginal: path => Path.GetFileName(path) == "Kestrel.Hana.1.var" ? copy : null).Plan(run);

        StageAndApply(plan);
        Assert.Equal(original, File.ReadAllBytes(package));
    }

    [Fact]
    public void The_action_logs_of_every_saved_version_read_into_applies_without_errors()
    {
        foreach (var version in Directory.GetDirectories(Path.Combine(RepoRoot(), "tests", "Fixtures", "Data")))
        {
            var folder = _temp.Combine("compat", Path.GetFileName(version));
            Directory.CreateDirectory(folder);
            File.Copy(Path.Combine(version, ActionLog.FileName), Path.Combine(folder, ActionLog.FileName));

            var history = ApplyHistory.From(new ActionLog(folder).ReadAll().Entries);

            var run = Assert.Single(history);
            Assert.True(run.Legacy);
            // The saved paths aren't on this machine: listed as skipped, nothing staged.
            Assert.False(Planner().Plan(run).CanUndo);
        }
    }

    [Fact]
    public void An_undo_in_the_queue_survives_a_restart_with_its_expected_hash()
    {
        var file = Write(_addon, "a.var", "aaaa");
        Applied(("Delete", "Delete a", [PendingStep.Move(file, Path.Combine(_toBeDeleted, "a.var"))]));
        Stage(UndoLast());

        var step = Assert.Single(Assert.Single(Queue().Entries).Steps);

        Assert.Equal(FileHash.Sha256(Path.Combine(_toBeDeleted, "a.var")), step.ExpectedSha256);
    }

    [Fact]
    public void Pending_files_from_before_the_undo_load_without_an_expected_hash()
    {
        var saved = Path.Combine(RepoRoot(), "tests", "Fixtures", "Data", "0.9.7", PendingQueue.FileName);
        var folder = _temp.Combine("compat-pending");
        Directory.CreateDirectory(folder);
        File.Copy(saved, Path.Combine(folder, PendingQueue.FileName));

        var queue = new PendingQueue(folder, null!, _vam, () => new QueueLocations(null, null, null));

        Assert.NotEmpty(queue.Entries);
        Assert.All(queue.Entries.SelectMany(e => e.Steps), s => Assert.Null(s.ExpectedSha256));
    }

    // ---- helpers ----

    private FileOpsLocations Locations() => new(_addon, _archive);

    private QueueLocations QueueLocations() => new(_addon, _archive, _inbox, null, _toBeDeleted);

    private UndoPlanner Planner() => new(QueueLocations);

    private UndoPlan UndoLast() => Planner().Plan(ApplyHistory.From(_log.ReadAll().Entries)[0]);

    private PendingQueue Stage(UndoPlan plan)
    {
        var queue = Queue();
        Assert.Equal(plan.Entries.Count, UndoPlanner.Stage(queue, plan));
        return queue;
    }

    private QueueRunReport StageAndApply(UndoPlan plan)
    {
        var queue = Stage(plan);
        Assert.All(queue.DryRun().Entries, e => Assert.Equal(EntryRunStatus.WouldRun, e.Status));
        var report = queue.Apply(false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        return report;
    }

    private void Applied(params (string Action, string Title, PendingStep[] Steps)[] entries)
    {
        var queue = Queue();
        foreach (var (action, title, steps) in entries)
            queue.Stage(action, title, steps);
        var report = queue.Apply(false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
    }

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(Locations, _vam, _bin), _log),
            _vam,
            QueueLocations);

    private static ActionLogEntry Legacy(DateTimeOffset when, FileOpKind kind, string source, string? destination, string? content, bool dryRun = false) => new()
    {
        Timestamp = when,
        Action = kind,
        Result = dryRun ? FileOpOutcome.WouldRun : FileOpOutcome.Done,
        DryRun = dryRun,
        Source = source,
        Destination = destination,
        Sha256 = content is null ? null : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))),
        Size = content?.Length,
    };

    private static void VarRepackerCopyWithout(string source, string temp, string entry)
    {
        using var input = System.IO.Compression.ZipFile.OpenRead(source);
        using var output = System.IO.Compression.ZipFile.Open(temp, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var e in input.Entries.Where(e => e.FullName != entry))
        {
            var copy = output.CreateEntry(e.FullName);
            using var from = e.Open();
            using var to = copy.Open();
            from.CopyTo(to);
        }
    }

    private static string Write(string folder, string name, string content)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(p => p, p => FileHash.Sha256(p) + "|" + File.GetLastWriteTimeUtc(p).Ticks, StringComparer.OrdinalIgnoreCase);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found.");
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
