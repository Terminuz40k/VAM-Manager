using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Archive;

/// <summary>R1-3: Delete moves installed packages to the To be deleted folder; nothing is deleted.</summary>
public class DeletePlannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _toBeDeleted;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly List<string> _recycled = [];

    public DeletePlannerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _toBeDeleted = Directory.CreateDirectory(_temp.Combine("To be deleted")).FullName;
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
    public async Task An_installed_package_moves_to_the_To_be_deleted_folder_on_Apply()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(Directory.CreateDirectory(Path.Combine(_addon, "Looks")).FullName);
        var bytes = File.ReadAllBytes(installed);
        var index = await Index();
        var queue = Queue();

        var staged = DeletePlanner.Stage(queue, [index.ByPath(installed)!], _toBeDeleted, out var skipped, _ => ["Needed by 1 installed package"]);

        Assert.Equal(1, staged);
        Assert.Equal(0, skipped);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal("Delete Kestrel.Hana.1", entry.Title);
        Assert.Equal(["Needed by 1 installed package"], entry.Warnings);
        Assert.True(File.Exists(installed));

        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(allowWhileVamRunning: false).Entries).Status);
        Assert.False(File.Exists(installed));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var")));
        Assert.Empty(_recycled);
        Assert.Contains(_log.ReadAll().Entries, e => e.Action == FileOpKind.Move && e.Source == installed);
    }

    [Fact]
    public async Task A_name_already_there_or_queued_gets_a_number_and_nothing_is_overwritten()
    {
        File.WriteAllText(Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var"), "deleted earlier");
        var top = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        var sub = new VarBuilder("Kestrel", "Hana", 1).Build(Directory.CreateDirectory(Path.Combine(_addon, "Looks")).FullName);
        var index = await Index();
        var queue = Queue();

        DeletePlanner.Stage(queue, [index.ByPath(top)!], _toBeDeleted, out _);
        DeletePlanner.Stage(queue, [index.ByPath(sub)!, index.ByPath(top)!], _toBeDeleted, out _);

        Assert.Equal(
            [Path.Combine(_toBeDeleted, "Kestrel.Hana.1 (2).var"), Path.Combine(_toBeDeleted, "Kestrel.Hana.1 (3).var")],
            queue.Entries.Select(e => e.Steps.Single().Destination));
        queue.Apply(allowWhileVamRunning: false);
        Assert.Equal("deleted earlier", File.ReadAllText(Path.Combine(_toBeDeleted, "Kestrel.Hana.1.var")));
    }

    [Fact]
    public async Task Archive_only_packages_are_never_deleted()
    {
        var archived = new VarBuilder("Moss", "Grove", 1).Build(Directory.CreateDirectory(Path.Combine(_archive, "Moss")).FullName);
        var index = await Index();
        var queue = Queue();

        Assert.Equal(0, DeletePlanner.Stage(queue, [index.ByPath(archived)!], _toBeDeleted, out var skipped));

        Assert.Equal(1, skipped);
        Assert.Equal(0, queue.Count);
        Assert.Equal("Nothing new to delete · 1 only in the archive, which is never deleted from", DeletePlanner.Notice(1, 0, 1));
    }

    [Fact]
    public void Notice_says_where_the_files_go()
    {
        Assert.Equal("Staged 2 to delete: on Apply they move to the To be deleted folder · 1 already in the queue", DeletePlanner.Notice(3, 2, 0));
        Assert.Equal("Staged 1 to delete: on Apply it moves to the To be deleted folder", DeletePlanner.Notice(1, 1, 0));
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class Bin(List<string> sent) : IRecycleBin
    {
        public void Send(string path) => sent.Add(path);
    }
}
