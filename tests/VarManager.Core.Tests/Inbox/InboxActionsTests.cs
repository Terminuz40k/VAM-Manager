using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Inbox;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Inbox;

public class InboxActionsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly string _data;
    private readonly RecordingRecycleBin _bin = new();

    public InboxActionsTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), _bin), new ActionLog(_data)),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, _inbox));

    private InboxItem Item(string inboxFile)
    {
        var index = new LibraryScanner().FullScan(new ScanLocations(_addon, _archive, _inbox)).Index!;
        return new InboxClassifier().Classify(index.ByPath(inboxFile)!, index);
    }

    private PendingEntry Stage(PendingQueue queue, InboxItem item, InboxAction action)
    {
        var entry = InboxActions.Stage(queue, item, action, _archive, _addon, out var problem);
        Assert.Null(problem);
        return entry!;
    }

    [Theory]
    [InlineData(InboxClass.Duplicate, InboxAction.Delete)]
    [InlineData(InboxClass.Reupload, InboxAction.KeepBoth)]
    [InlineData(InboxClass.OlderVersion, InboxAction.ArchiveOnly)]
    [InlineData(InboxClass.NewerVersion, InboxAction.Import)]
    [InlineData(InboxClass.New, InboxAction.Import)]
    [InlineData(InboxClass.Unrecognised, InboxAction.Skip)]
    public void Each_class_suggests_an_action_it_allows(InboxClass c, InboxAction expected)
    {
        Assert.Equal(expected, InboxActions.Suggested(c));
        Assert.Contains(expected, InboxActions.Allowed(c));
    }

    [Fact]
    public void Keep_both_is_offered_only_for_re_uploads()
    {
        foreach (var c in Enum.GetValues<InboxClass>().Where(c => c != InboxClass.Reupload))
            Assert.DoesNotContain(InboxAction.KeepBoth, InboxActions.Allowed(c));
    }

    [Fact]
    public void Import_moves_the_file_into_AddonPackages_and_keeps_no_archive_copy()
    {
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);
        var queue = Queue();
        var item = Item(inbox);
        var hash = FileHash.Sha256(inbox);

        Stage(queue, item, InboxAction.Import);
        Assert.True(File.Exists(inbox));
        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.False(Directory.Exists(Path.Combine(_archive, "Kestrel")));
        Assert.Equal(hash, FileHash.Sha256(Path.Combine(_addon, "Kestrel.Hana.1.var")));
        Assert.False(File.Exists(inbox));
        Assert.Empty(_bin.Sent);
    }

    [Fact]
    public void Archive_only_leaves_AddonPackages_alone()
    {
        new VarBuilder("Kestrel", "Hana", 5).Build(_addon);
        var inbox = new VarBuilder("Kestrel", "Hana", 3).Build(_inbox);
        var queue = Queue();

        Stage(queue, Item(inbox), InboxAction.ArchiveOnly);
        queue.Apply(allowWhileVamRunning: false);

        Assert.True(File.Exists(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.3.var")));
        Assert.False(File.Exists(Path.Combine(_addon, "Kestrel.Hana.3.var")));
        Assert.False(File.Exists(inbox));
    }

    [Fact]
    public void Import_needs_no_archive_folder()
    {
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);

        var entry = InboxActions.Stage(Queue(), Item(inbox), InboxAction.Import, null, _addon, out var problem);

        Assert.Null(problem);
        Assert.Equal(PendingStepKind.Move, Assert.Single(entry!.Steps).Kind);
        Assert.Equal(new FileInfo(inbox).Length, entry.Size);
    }

    [Fact]
    public void Deleting_a_duplicate_of_an_archived_file_is_backed_by_that_copy()
    {
        var archived = new VarBuilder("Kestrel", "Hana", 1).Build(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName);
        var inbox = Path.Combine(_inbox, "Kestrel.Hana.1.var");
        File.Copy(archived, inbox);
        var queue = Queue();

        var entry = Stage(queue, Item(inbox), InboxAction.Delete);
        queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(PendingStepKind.Delete, Assert.Single(entry.Steps).Kind);
        Assert.False(File.Exists(inbox));
        Assert.Empty(_bin.Sent);
        Assert.True(File.Exists(archived));
    }

    [Fact]
    public void Deleting_without_an_identical_archive_copy_goes_to_the_Recycle_Bin()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        var inbox = Path.Combine(_inbox, "Kestrel.Hana.1.var");
        File.Copy(installed, inbox);
        var queue = Queue();

        var entry = Stage(queue, Item(inbox), InboxAction.Delete);
        queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(PendingStepKind.Recycle, Assert.Single(entry.Steps).Kind);
        Assert.Single(entry.Warnings);
        Assert.Equal([inbox], _bin.Sent);
    }

    [Fact]
    public void Keep_both_archives_the_re_upload_under_reuploads_dated_by_the_file()
    {
        var archived = new VarBuilder("Kestrel", "Hana", 1).Build(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName);
        var original = File.ReadAllBytes(archived);
        var inbox = new VarBuilder("Kestrel", "Hana", 1).WithDescription("re-uploaded").Build(_inbox);
        File.SetLastWriteTime(inbox, new DateTime(2026, 10, 30, 12, 0, 0));
        var queue = Queue();

        Stage(queue, Item(inbox), InboxAction.KeepBoth);
        queue.Apply(allowWhileVamRunning: false);

        Assert.True(File.Exists(Path.Combine(_archive, "Kestrel", "_reuploads", "2026-10-30", "Kestrel.Hana.1.var")));
        Assert.Equal(original, File.ReadAllBytes(archived));
        Assert.False(File.Exists(inbox));
    }

    [Fact]
    public void The_inbox_file_stays_when_the_archive_copy_fails()
    {
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);
        var queue = Queue();
        Stage(queue, Item(inbox), InboxAction.ArchiveOnly);
        // Something takes the archive name after staging: the move fails and never overwrites it.
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var"), "other");

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Failed, Assert.Single(report.Entries).Status);
        Assert.True(File.Exists(inbox));
    }

    [Fact]
    public void Skip_stages_nothing_and_a_disallowed_action_is_refused()
    {
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);
        var queue = Queue();
        var item = Item(inbox);

        Assert.Null(InboxActions.Stage(queue, item, InboxAction.Skip, _archive, _addon, out var none));
        Assert.Null(none);
        Assert.Null(InboxActions.Stage(queue, item, InboxAction.KeepBoth, _archive, _addon, out var problem));
        Assert.NotNull(problem);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Archive_actions_need_an_archive_folder()
    {
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);

        Assert.Null(InboxActions.Stage(Queue(), Item(inbox), InboxAction.ArchiveOnly, null, _addon, out var problem));
        Assert.Contains("archive folder", problem);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class RecordingRecycleBin : IRecycleBin
    {
        public List<string> Sent { get; } = [];

        public void Send(string path)
        {
            Sent.Add(path);
            File.Delete(path);
        }
    }
}
