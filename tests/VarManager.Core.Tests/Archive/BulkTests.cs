using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Archive;

/// <summary>D8-2: Disable and Enable for a whole creator, tag or collection, staged as one group.</summary>
public class BulkTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;

    public BulkTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoBin()), new ActionLog(_data)),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null));
        return service.Current;
    }

    [Fact]
    public async Task Disable_for_a_creator_stages_every_installed_package_under_one_group()
    {
        new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        new VarBuilder("kestrel", "Mei", 2).Build(Directory.CreateDirectory(Path.Combine(_addon, "Sub")).FullName);
        new VarBuilder("Velvet", "Noor", 1).Build(_addon);
        var index = await Index();
        var queue = Queue();

        var records = BulkSelection.Installed(index, BulkSelection.ByCreator("KESTREL"));
        var plan = new DisablePlanner().Plan(records, _archive, index);
        var staged = DisablePlanner.Stage(queue, plan, group: "Disable · creator Kestrel");

        Assert.Equal(2, staged);
        Assert.All(queue.Entries, e => Assert.Equal("Disable · creator Kestrel", e.GroupName));
        Assert.All(queue.Entries, e => Assert.Equal(DisablePlanner.Action, e.Action));

        // The group survives a restart (pending.json) and can be removed as a whole.
        var reloaded = Queue();
        Assert.Equal(["Disable · creator Kestrel", "Disable · creator Kestrel"], reloaded.Entries.Select(e => e.GroupName));
        reloaded.RemoveGroup("Disable · creator Kestrel");
        Assert.Empty(reloaded.Entries);
    }

    [Fact]
    public async Task Enable_for_a_group_picks_one_archive_file_per_package_that_is_not_installed()
    {
        var creator = Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName;
        new VarBuilder("Kestrel", "Hana", 1).Build(creator);
        new VarBuilder("Kestrel", "Hana", 1).WithDescription("re-upload").Build(Directory.CreateDirectory(Path.Combine(creator, "_reuploads", "2026-10-01")).FullName);
        new VarBuilder("Kestrel", "Mei", 2).Build(creator);
        new VarBuilder("Kestrel", "Mei", 2).Build(_addon);
        var index = await Index();

        var records = BulkSelection.Enableable(index, BulkSelection.ByPackageIds(["Kestrel.Hana", "Kestrel.Mei"]));

        var hana = Assert.Single(records);
        Assert.Equal("Kestrel.Hana.1", hana.FullName);
        Assert.False(hana.IsReupload);
    }

    [Fact]
    public void Entries_staged_without_a_group_are_grouped_by_action()
    {
        var file = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        var queue = Queue();

        var entry = queue.Stage("Archive", "Archive Kestrel.Hana.1", [PendingStep.Copy(file, Path.Combine(_archive, "x.var"))]);

        Assert.Null(entry.Group);
        Assert.Equal("Archive", entry.GroupName);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException();
    }
}
