using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Archive;

public class RestorePlannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;

    public RestorePlannerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, _archive, null);

    private string Archived(VarBuilder builder, string? subfolder = null) =>
        builder.Build(Directory.CreateDirectory(Path.Combine(_archive, builder.Creator, subfolder ?? "")).FullName);

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoRecycleBin()), new ActionLog(_data)),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<LibraryService> Scanned()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(Locations);
        return service;
    }

    [Fact]
    public async Task Restoring_a_missing_dependency_fills_the_gap_and_updates_the_index()
    {
        new VarBuilder("Scene", "Main", 1).DependsOn("Kestrel.Hana.latest").Build(_addon);
        Archived(new VarBuilder("Kestrel", "Hana", 3));
        var service = await Scanned();
        var missing = Assert.Single(new DependencyGraph(service.Current).MissingReport());
        Assert.NotNull(missing.AvailableElsewhere);
        var queue = Queue();

        var plan = RestorePlanner.Plan([missing.AvailableElsewhere!], _addon, service.Current);
        Assert.Equal(1, RestorePlanner.Stage(queue, plan));
        Assert.All(queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        await service.RefreshAsync(Locations);

        Assert.Empty(new DependencyGraph(service.Current).MissingReport());
        Assert.True(File.Exists(Path.Combine(_addon, "Kestrel.Hana.3.var")));
        Assert.True(File.Exists(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.3.var")));
        var restored = service.Current.ByPath(Path.Combine(_addon, "Kestrel.Hana.3.var"))!;
        Assert.Equal(ArchiveState.Archived, ArchiveStatusResolver.For(restored, service.Current).State);
    }

    [Fact]
    public async Task A_package_that_is_installed_already_is_not_restored()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 3);
        builder.Build(Directory.CreateDirectory(Path.Combine(_addon, "Looks")).FullName);
        var archived = Archived(builder);
        var service = await Scanned();

        var item = Assert.Single(RestorePlanner.Plan([service.Current.ByPath(archived)!], _addon, service.Current));

        Assert.Equal(RestorePlanOutcome.AlreadyInstalled, item.Outcome);
    }

    [Fact]
    public async Task A_file_with_that_name_in_AddonPackages_is_a_conflict_and_never_overwritten()
    {
        var archived = Archived(new VarBuilder("Kestrel", "Hana", 3));
        var service = await Scanned();
        var record = service.Current.ByPath(archived)!;
        // Arrives after the scan, so the index doesn't know it is installed.
        File.WriteAllText(Path.Combine(_addon, "Kestrel.Hana.3.var"), "something else");

        var item = Assert.Single(RestorePlanner.Plan([record], _addon, service.Current));

        Assert.Equal(RestorePlanOutcome.Conflict, item.Outcome);
        Assert.Equal(0, RestorePlanner.Stage(Queue(), [item]));
        Assert.Equal("something else", File.ReadAllText(Path.Combine(_addon, "Kestrel.Hana.3.var")));
    }

    [Fact]
    public async Task Of_a_main_copy_and_a_re_upload_only_the_first_asked_for_is_staged()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 3);
        var main = Archived(builder);
        var reupload = Archived(builder.WithDescription("re-uploaded"), Path.Combine(IndexRecord.ReuploadsFolder, "2026-10-30"));
        var service = await Scanned();
        var queue = Queue();

        var plan = RestorePlanner.Plan([service.Current.ByPath(reupload)!, service.Current.ByPath(main)!], _addon, service.Current);

        Assert.Equal([RestorePlanOutcome.Staged, RestorePlanOutcome.Conflict], plan.Select(i => i.Outcome));
        Assert.Equal(1, RestorePlanner.Stage(queue, plan));
        Assert.Contains("re-upload", Assert.Single(Assert.Single(queue.Entries).Warnings));
    }

    [Fact]
    public async Task Restoring_twice_stages_it_once()
    {
        var archived = Archived(new VarBuilder("Kestrel", "Hana", 3));
        var service = await Scanned();
        var queue = Queue();
        var record = service.Current.ByPath(archived)!;

        RestorePlanner.Stage(queue, RestorePlanner.Plan([record], _addon, service.Current));
        var plan = RestorePlanner.Plan([record], _addon, service.Current);
        var again = RestorePlanner.Stage(queue, plan);

        Assert.Equal(0, again);
        Assert.Equal(1, queue.Count);
        Assert.Equal("Nothing new to restore · 1 already in the queue", RestorePlanner.Notice(plan, again));
    }

    [Fact]
    public async Task The_same_archive_file_asked_for_twice_is_planned_once()
    {
        var archived = Archived(new VarBuilder("Kestrel", "Hana", 3));
        var service = await Scanned();
        var record = service.Current.ByPath(archived)!;

        var plan = RestorePlanner.Plan([record, record], _addon, service.Current);

        Assert.Equal(RestorePlanOutcome.Staged, Assert.Single(plan).Outcome);
    }

    [Fact]
    public void Installed_files_are_skipped()
    {
        var record = new IndexRecord { Path = Path.Combine(_addon, "A.B.1.var"), Location = PackageLocation.AddonPackages, FullName = "A.B.1" };

        var item = Assert.Single(RestorePlanner.Plan([record], _addon, new PackageIndex([record])));

        Assert.Equal(RestorePlanOutcome.Skipped, item.Outcome);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Restoring never deletes.");
    }
}
