using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Inbox;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Inbox;

/// <summary>D5-3: Keep both and switch, the action log, and re-uploads never overwriting the archive.</summary>
public class InboxSwitchTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly List<string> _recycled = [];

    public InboxSwitchTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new Bin(_recycled)), _log),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, _inbox));

    /// <summary>Scans with the archive check, so the installed file's archive copy is known by hash.</summary>
    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, _inbox));
        return service.Current;
    }

    private (string Installed, string Archived, string Inbox) ReuploadSetup()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1);
        var installed = builder.Build(Directory.CreateDirectory(Path.Combine(_addon, "Looks")).FullName);
        var archived = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var");
        File.Copy(installed, archived);
        var inbox = builder.WithDescription("re-uploaded with a fix").Build(_inbox);
        File.SetLastWriteTime(inbox, new DateTime(2026, 10, 30, 9, 0, 0));
        return (installed, archived, inbox);
    }

    [Fact]
    public async Task Switching_keeps_both_in_the_archive_and_installs_the_re_upload_in_place()
    {
        var (installed, archived, inbox) = ReuploadSetup();
        var original = File.ReadAllBytes(installed);
        var reupload = File.ReadAllBytes(inbox);
        var index = await Index();
        var item = new InboxClassifier().Classify(index.ByPath(inbox)!, index);
        var queue = Queue();

        var entry = InboxActions.Stage(queue, item, InboxAction.KeepBothAndSwitch, _archive, _addon, out var problem, index);
        Assert.Null(problem);
        Assert.Empty(entry!.Warnings);
        Assert.Equal(PendingStepKind.Delete, entry.Steps[1].Kind);

        Assert.All(queue.DryRun().Entries, e => Assert.Equal(EntryRunStatus.WouldRun, e.Status));
        Assert.Equal(original, File.ReadAllBytes(installed));

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.Equal(reupload, File.ReadAllBytes(installed));
        Assert.Equal(original, File.ReadAllBytes(archived));
        Assert.Equal(reupload, File.ReadAllBytes(Path.Combine(_archive, "Kestrel", "_reuploads", "2026-10-30", "Kestrel.Hana.1.var")));
        Assert.False(File.Exists(inbox));
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task Without_a_verified_archive_copy_the_installed_file_goes_to_the_Recycle_Bin()
    {
        var (installed, archived, inbox) = ReuploadSetup();
        File.Delete(archived);
        // Another, different file is the archive's main copy, so the installed one isn't archived.
        new VarBuilder("Kestrel", "Hana", 1).WithDescription("older upload").Build(Path.GetDirectoryName(archived)!);
        var index = await Index();
        var item = new InboxClassifier().Classify(index.ByPath(inbox)!, index);
        var queue = Queue();

        var entry = InboxActions.Stage(queue, item, InboxAction.KeepBothAndSwitch, _archive, _addon, out _, index);
        queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(PendingStepKind.Recycle, entry!.Steps[1].Kind);
        Assert.Single(entry.Warnings);
        Assert.Equal([installed], _recycled);
        Assert.True(File.Exists(installed));
    }

    [Fact]
    public async Task Switching_needs_an_installed_copy()
    {
        var (installed, _, inbox) = ReuploadSetup();
        File.Delete(installed);
        var index = await Index();
        var item = new InboxClassifier().Classify(index.ByPath(inbox)!, index);

        Assert.Null(InboxActions.Stage(Queue(), item, InboxAction.KeepBothAndSwitch, _archive, _addon, out var problem, index));
        Assert.Contains("Keep both", problem);
    }

    [Fact]
    public async Task A_re_upload_never_overwrites_an_archive_file()
    {
        var (_, _, inbox) = ReuploadSetup();
        var index = await Index();
        var item = new InboxClassifier().Classify(index.ByPath(inbox)!, index);
        var queue = Queue();
        InboxActions.Stage(queue, item, InboxAction.KeepBoth, _archive, _addon, out _);
        var taken = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel", "_reuploads", "2026-10-30")).FullName, "Kestrel.Hana.1.var");
        File.WriteAllText(taken, "an earlier re-upload that day");

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Failed, Assert.Single(report.Entries).Status);
        Assert.Equal("an earlier re-upload that day", File.ReadAllText(taken));
        Assert.True(File.Exists(inbox));
    }

    [Fact]
    public async Task Each_applied_action_is_in_the_action_log()
    {
        var (_, _, reupload) = ReuploadSetup();
        var fresh = new VarBuilder("Velvet", "Noor", 1).Build(_inbox);
        var index = await Index();
        var classifier = new InboxClassifier();
        var queue = Queue();
        InboxActions.Stage(queue, classifier.Classify(index.ByPath(reupload)!, index), InboxAction.KeepBoth, _archive, _addon, out _);
        InboxActions.Stage(queue, classifier.Classify(index.ByPath(fresh)!, index), InboxAction.Import, _archive, _addon, out _);

        queue.Apply(allowWhileVamRunning: false);

        var applied = _log.ReadAll().Entries.Where(e => !e.DryRun).ToList();
        // Keep both: copy + delete; import: two copies + delete.
        Assert.Equal(5, applied.Count);
        Assert.All(applied, e => Assert.Equal(FileOpOutcome.Done, e.Result));
        Assert.Equal(2, applied.Count(e => e.Action == FileOpKind.Delete && string.Equals(e.Source, fresh, StringComparison.OrdinalIgnoreCase) || e.Action == FileOpKind.Delete && string.Equals(e.Source, reupload, StringComparison.OrdinalIgnoreCase)));
        Assert.All(applied, e => Assert.NotNull(e.Sha256));
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class Bin(List<string> sent) : IRecycleBin
    {
        public void Send(string path)
        {
            sent.Add(path);
            // Keep the file, so a test can see what the Recycle Bin would have received.
            File.Copy(path, path + ".recycled");
            File.Delete(path);
            File.Move(path + ".recycled", path);
        }
    }
}
