using VarManager.Core.Cleanup;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Cleanup;

/// <summary>D9-5: removing duplicate extras goes through the queue and the file-operation rules.</summary>
public class DuplicateRemovalTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly List<string> _recycled = [];

    public DuplicateRemovalTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new Bin(_recycled)), _log),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null));
        return service.Current;
    }

    [Fact]
    public async Task Extras_are_deleted_against_the_archive_or_moved_to_be_deleted_and_the_kept_copy_stays()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1);
        var keep = builder.Build(Directory.CreateDirectory(Path.Combine(_addon, "Looks")).FullName);
        var archivedExtra = Path.Combine(_addon, "Kestrel.Hana.1.var");
        File.Copy(keep, archivedExtra);
        File.Copy(keep, Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var"));
        var other = new VarBuilder("Gale", "Bob", 3).Build(Directory.CreateDirectory(Path.Combine(_addon, "Kept")).FullName);
        var otherExtra = new VarBuilder("Gale", "Bob", 3).WithDescription("a different copy").Build(_addon);
        var index = await Index();
        var groups = new CleanupAnalyzer(index).Duplicates();
        var queue = Queue();
        var toBeDeleted = Directory.CreateDirectory(_temp.Combine("To be deleted")).FullName;
        File.WriteAllText(Path.Combine(toBeDeleted, "Gale.Bob.3.var"), "deleted earlier, not emptied yet");

        Assert.Equal(2, DuplicateRemoval.Stage(queue, groups, index, _addon, toBeDeleted));
        Assert.Equal(0, DuplicateRemoval.Stage(queue, groups, index, _addon, toBeDeleted));

        var hana = queue.Entries.Single(e => e.Title.Contains("Kestrel"));
        Assert.Equal("Remove duplicate Kestrel.Hana.1 (top of AddonPackages)", hana.Title);
        Assert.Equal(PendingStepKind.Delete, Assert.Single(hana.Steps).Kind);
        var bob = queue.Entries.Single(e => e.Title.Contains("Gale"));
        Assert.Equal(PendingStepKind.Move, Assert.Single(bob.Steps).Kind);
        Assert.Contains("No identical copy in the archive: it moves to the To be deleted folder.", bob.Warnings);

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        Assert.False(File.Exists(archivedExtra));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(other));
        Assert.Empty(_recycled);
        Assert.False(File.Exists(otherExtra));
        Assert.True(File.Exists(Path.Combine(toBeDeleted, "Gale.Bob.3 (2).var")));
        Assert.Equal("deleted earlier, not emptied yet", File.ReadAllText(Path.Combine(toBeDeleted, "Gale.Bob.3.var")));
        var logged = _log.ReadAll().Entries.Where(e => !e.DryRun).ToList();
        Assert.Contains(logged, e => e.Action == FileOpKind.Delete && e.Source == archivedExtra);
        Assert.Contains(logged, e => e.Action == FileOpKind.Move && e.Source == otherExtra);
    }

    [Fact]
    public async Task Without_a_To_be_deleted_folder_only_archived_extras_are_staged()
    {
        new VarBuilder("Gale", "Bob", 3).Build(Directory.CreateDirectory(Path.Combine(_addon, "Kept")).FullName);
        new VarBuilder("Gale", "Bob", 3).WithDescription("a different copy").Build(_addon);
        var index = await Index();

        Assert.Equal(0, DuplicateRemoval.Stage(Queue(), new CleanupAnalyzer(index).Duplicates(), index, _addon));
    }

    [Fact]
    public void Notice_counts_what_was_queued_before()
    {
        Assert.Equal("Staged 2 duplicates to remove · 1 already in the queue", DuplicateRemoval.Notice(3, 2));
        Assert.Equal("Nothing new to remove · 1 already in the queue", DuplicateRemoval.Notice(1, 0));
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
            File.Delete(path);
        }
    }
}
