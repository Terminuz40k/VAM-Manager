using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Archive;

/// <summary>R1-14: Keep parks looks in the Keep folder with an archive copy; Move back returns them.</summary>
public class KeepPlannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _keep;
    private readonly string _data;

    public KeepPlannerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _keep = Directory.CreateDirectory(_temp.Combine("Keep")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new Bin()), new ActionLog(_data)),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null, _keep));
        return service.Current;
    }

    private static void ApplyAll(PendingQueue queue) =>
        Assert.All(queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));

    [Fact]
    public async Task Keep_archives_an_installed_look_first_then_moves_it_under_its_subfolder()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(Directory.CreateDirectory(Path.Combine(_addon, "Looks")).FullName);
        var bytes = File.ReadAllBytes(installed);
        var index = await Index();
        var queue = Queue();

        var plan = new KeepPlanner().PlanKeep([index.ByPath(installed)!], _keep, _addon, _archive, index);
        var staged = KeepPlanner.Stage(queue, plan, KeepPlanner.Action);

        Assert.Equal(1, staged);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal("Keep Kestrel.Hana.1", entry.Title);
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Move], entry.Steps.Select(s => s.Kind));
        Assert.Equal("Staged 1 to keep: apply it on the Pending screen", KeepPlanner.Notice(plan, staged, KeepPlanner.Action));

        ApplyAll(queue);
        Assert.False(File.Exists(installed));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_keep, "Looks", "Kestrel.Hana.1.var")));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")));

        // Move back puts it where it was.
        index = await Index();
        var kept = index.ByFullName("Kestrel.Hana.1").Single(r => r.Location == PackageLocation.Keep);
        queue = Queue();
        var back = KeepPlanner.PlanMoveBack([kept], _keep, _addon, index);
        Assert.Equal(1, KeepPlanner.Stage(queue, back, KeepPlanner.BackAction, "Move kept looks back to AddonPackages (1)"));
        Assert.Equal("Move Kestrel.Hana.1 back to AddonPackages", Assert.Single(queue.Entries).Title);
        ApplyAll(queue);
        Assert.Equal(bytes, File.ReadAllBytes(installed));
        Assert.Empty(Directory.GetFiles(_keep, "*.var", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_installed_look_already_archived_only_moves()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        File.Copy(installed, Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var"));
        var index = await Index();

        var plan = new KeepPlanner().PlanKeep([index.ByPath(installed)!], _keep, _addon, _archive, index);

        Assert.Equal([PendingStepKind.Move], Assert.Single(plan).Steps.Select(s => s.Kind));
        Assert.Equal(Path.Combine(_keep, "Kestrel.Hana.1.var"), plan[0].Destination);
    }

    [Fact]
    public async Task An_archived_look_is_copied_and_the_archive_keeps_it()
    {
        var archived = new VarBuilder("Moss", "Grove", 2).Build(Directory.CreateDirectory(Path.Combine(_archive, "Moss")).FullName);
        var index = await Index();
        var queue = Queue();

        var plan = new KeepPlanner().PlanKeep([index.ByPath(archived)!], _keep, _addon, _archive, index);
        KeepPlanner.Stage(queue, plan, KeepPlanner.Action);

        Assert.Equal([PendingStepKind.Copy], Assert.Single(queue.Entries).Steps.Select(s => s.Kind));
        ApplyAll(queue);
        Assert.True(File.Exists(archived));
        Assert.True(File.Exists(Path.Combine(_keep, "Moss.Grove.2.var")));
    }

    [Fact]
    public async Task Nothing_is_overwritten_and_kept_or_installed_packages_are_skipped()
    {
        var a = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        File.WriteAllText(Path.Combine(_keep, "Kestrel.Hana.1.var"), "kept earlier");
        var b = new VarBuilder("Velvet", "Noor", 1).Build(_keep);
        new VarBuilder("Velvet", "Noor", 1).Build(Directory.CreateDirectory(Path.Combine(_addon, "Sub")).FullName);
        var index = await Index();

        var keep = new KeepPlanner().PlanKeep([index.ByPath(a)!, index.ByPath(b)!], _keep, _addon, _archive, index);
        var back = KeepPlanner.PlanMoveBack([index.ByPath(b)!], _keep, _addon, index);

        Assert.All(keep, i => Assert.False(i.IsStaged));
        Assert.Equal("already in the Keep folder", keep.Single(i => i.Record.Path == a).Skipped);
        Assert.Equal("already installed", Assert.Single(back).Skipped);
        Assert.Equal("Nothing new to keep · 2 skipped (2 already in the Keep folder)", KeepPlanner.Notice(keep, 0, KeepPlanner.Action));
    }

    [Fact]
    public async Task Staging_twice_queues_once_and_no_archive_folder_says_so()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 1).Build(_addon);
        var index = await Index();
        var queue = Queue();
        var planner = new KeepPlanner();

        KeepPlanner.Stage(queue, planner.PlanKeep([index.ByPath(installed)!], _keep, _addon, _archive, index), KeepPlanner.Action);
        var again = planner.PlanKeep([index.ByPath(installed)!], _keep, _addon, _archive, index);
        Assert.Equal(0, KeepPlanner.Stage(queue, again, KeepPlanner.Action));
        Assert.Equal("Nothing new to keep · 1 already in the queue", KeepPlanner.Notice(again, 0, KeepPlanner.Action));

        var noArchive = planner.PlanKeep([index.ByPath(installed)!], _keep, _addon, null, index);
        Assert.StartsWith("choose an archive folder", Assert.Single(noArchive).Skipped);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class Bin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Keep never recycles");
    }
}
