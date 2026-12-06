using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Archive;

/// <summary>D8-1: Disable and Enable through the pending queue.</summary>
public class DisableEnableTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly UserStore _user;
    private readonly List<string> _recycled = [];

    public DisableEnableTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
        _user = new UserStore(_data);
        _user.Load();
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

    private (PendingQueue Queue, IReadOnlyList<DisablePlanItem> Plan) StageDisable(PackageIndex index, string path)
    {
        var queue = Queue();
        var plan = new DisablePlanner().Plan([index.ByPath(path)!], _archive, index);
        DisablePlanner.Stage(queue, plan);
        return (queue, plan);
    }

    private QueueRunReport Apply(PendingQueue queue)
    {
        var report = queue.Apply(allowWhileVamRunning: false);
        DisabledRecords.Update(report, _user, _addon);
        return report;
    }

    [Fact]
    public async Task An_archived_package_is_deleted_against_its_verified_copy()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        var archived = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var");
        File.Copy(installed, archived);
        var (queue, plan) = StageDisable(await Index(), installed);

        var entry = Assert.Single(queue.Entries);
        Assert.Equal(DisablePlanner.Action, entry.Action);
        Assert.Equal([PendingStepKind.Delete], entry.Steps.Select(s => s.Kind));
        Assert.Equal(archived, entry.Steps[0].ArchiveCopy);
        Assert.True(File.Exists(installed));

        Assert.Equal(EntryRunStatus.Done, Assert.Single(Apply(queue).Entries).Status);
        Assert.False(File.Exists(installed));
        Assert.True(File.Exists(archived));
        Assert.Empty(_recycled);
        Assert.Contains(_log.ReadAll().Entries, e => e.Action == FileOpKind.Delete && e.Source == installed && e.Sha256 is not null);
    }

    [Fact]
    public async Task A_package_with_no_archive_copy_is_archived_first()
    {
        var installed = new VarBuilder("Velvet", "Noor", 2).Build(_addon);
        var bytes = File.ReadAllBytes(installed);
        var (queue, plan) = StageDisable(await Index(), installed);

        Assert.True(Assert.Single(plan).NeedsCopy);
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Delete], queue.Entries.Single().Steps.Select(s => s.Kind));
        Assert.Equal("Staged 1 to archive: apply it on the Pending screen", DisablePlanner.Notice(plan, 1));

        Apply(queue);

        Assert.False(File.Exists(installed));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_archive, "Velvet", "Velvet.Noor.2.var")));
    }

    [Fact]
    public async Task A_different_file_under_the_same_archive_name_is_kept_as_a_re_upload()
    {
        var installed = new VarBuilder("Gale", "Bob", 3).WithDescription("the installed one").Build(_addon);
        File.SetLastWriteTime(installed, new DateTime(2026, 9, 1, 12, 0, 0));
        new VarBuilder("Gale", "Bob", 3).WithDescription("an older upload").Build(Directory.CreateDirectory(Path.Combine(_archive, "Gale")).FullName);
        var (queue, _) = StageDisable(await Index(), installed);

        Apply(queue);

        Assert.True(File.Exists(Path.Combine(_archive, "Gale", "_reuploads", "2026-09-01", "Gale.Bob.3.var")));
        Assert.False(File.Exists(installed));
    }

    [Fact]
    public async Task Disable_never_deletes_without_a_hash_verified_archive_copy()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        var archived = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var");
        File.Copy(installed, archived);
        var (queue, _) = StageDisable(await Index(), installed);
        // The archive copy stops matching after staging (same size, different bytes).
        var bytes = File.ReadAllBytes(archived);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(archived, bytes);

        var result = Assert.Single(Apply(queue).Entries);

        Assert.NotEqual(EntryRunStatus.Done, result.Status);
        Assert.True(File.Exists(installed));
        Assert.Empty(_recycled);
        Assert.Null(_user.Disabled("Kestrel.Hana.1"));
    }

    [Fact]
    public async Task Enable_restores_to_the_original_subfolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_addon, "Looks", "Kestrel")).FullName;
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(folder);
        var bytes = File.ReadAllBytes(installed);
        var (queue, _) = StageDisable(await Index(), installed);
        Apply(queue);
        Assert.Equal(Path.Combine("Looks", "Kestrel"), _user.Disabled("kestrel.hana.1")!.Folder);

        var index = await Index();
        var archived = index.ByFullName("Kestrel.Hana.1").Single();
        var plan = EnablePlanner.Plan([archived], _addon, index, _user.Disabled);
        var enable = Queue();
        Assert.Equal(1, EnablePlanner.Stage(enable, plan));
        Apply(enable);

        Assert.Equal(bytes, File.ReadAllBytes(installed));
        Assert.Null(_user.Disabled("Kestrel.Hana.1"));
        Assert.True(File.Exists(archived.Path));
    }

    [Fact]
    public async Task Enable_puts_back_the_re_upload_that_was_disabled_not_the_main_copy()
    {
        var installed = new VarBuilder("Gale", "Bob", 3).WithDescription("the installed one").Build(_addon);
        var bytes = File.ReadAllBytes(installed);
        new VarBuilder("Gale", "Bob", 3).WithDescription("an older upload").Build(Directory.CreateDirectory(Path.Combine(_archive, "Gale")).FullName);
        Apply(StageDisable(await Index(), installed).Queue);

        var index = await Index();
        var main = index.ByFullName("Gale.Bob.3").Single(r => !r.IsReupload);
        var plan = EnablePlanner.Plan([main], _addon, index, _user.Disabled);
        var enable = Queue();
        EnablePlanner.Stage(enable, plan);
        Apply(enable);

        Assert.Equal(bytes, File.ReadAllBytes(installed));
    }

    [Fact]
    public async Task A_package_never_disabled_here_is_enabled_at_the_top()
    {
        var archived = new VarBuilder("Moss", "Grove", 1).Build(Directory.CreateDirectory(Path.Combine(_archive, "Moss")).FullName);
        var index = await Index();

        var item = Assert.Single(EnablePlanner.Plan([index.ByPath(archived)!], _addon, index, _user.Disabled));

        Assert.Equal(Path.Combine(_addon, "Moss.Grove.1.var"), item.Destination);
    }

    [Fact]
    public async Task A_package_imported_from_the_inbox_can_be_disabled()
    {
        var inboxFolder = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(inboxFolder);
        var service = new LibraryService(new IndexStore(_data));
        var locations = new ScanLocations(_addon, _archive, inboxFolder);
        await service.RefreshAsync(locations);
        var item = new Core.Inbox.InboxClassifier().Classify(service.Current.ByPath(inbox)!, service.Current);
        var queue = Queue();
        Core.Inbox.InboxActions.Stage(queue, item, Core.Inbox.InboxAction.Import, _archive, _addon, out _, service.Current);
        Apply(queue);
        await service.RefreshAsync(locations);
        var installed = Path.Combine(_addon, "Kestrel.Hana.1.var");

        var plan = new DisablePlanner().Plan([service.Current.ByPath(installed)!], _archive, service.Current);
        Assert.Equal(1, DisablePlanner.Stage(queue, plan));
        Assert.Equal(EntryRunStatus.Done, Assert.Single(Apply(queue).Entries).Status);

        Assert.False(File.Exists(installed));
        Assert.True(File.Exists(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")));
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
