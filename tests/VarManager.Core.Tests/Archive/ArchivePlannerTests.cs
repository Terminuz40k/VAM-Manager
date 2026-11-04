using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Archive;

public class ArchivePlannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;

    public ArchivePlannerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private IndexRecord Installed(string creator, string package, int version = 1, string? subfolder = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_addon, subfolder ?? "")).FullName;
        var path = new VarBuilder(creator, package, version).WithDescription(creator + package).Build(folder);
        return Record(path, PackageLocation.AddonPackages);
    }

    private static IndexRecord Record(string path, PackageLocation location)
    {
        var info = new FileInfo(path);
        var name = Path.GetFileNameWithoutExtension(path).Split('.');
        return new IndexRecord
        {
            Path = info.FullName,
            Location = location,
            FullName = string.Join('.', name),
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = info.Length,
            ModifiedUtc = info.LastWriteTimeUtc,
        };
    }

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoRecycleBin()), new ActionLog(_data)),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    [Fact]
    public void A_new_creator_gets_a_folder_named_as_the_creator_is_spelled()
    {
        var record = Installed("Kestrel", "Hana");

        var item = Assert.Single(new ArchivePlanner().Plan([record], _archive));

        Assert.Equal(ArchivePlanOutcome.Staged, item.Outcome);
        Assert.Equal(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var"), item.Destination);
    }

    [Fact]
    public void An_existing_creator_folder_is_used_whatever_its_case()
    {
        var existing = Directory.CreateDirectory(Path.Combine(_archive, "KESTREL")).FullName;

        var item = Assert.Single(new ArchivePlanner().Plan([Installed("Kestrel", "Hana")], _archive));

        Assert.Equal(Path.Combine(existing, "Kestrel.Hana.1.var"), item.Destination);
    }

    [Fact]
    public void An_identical_file_already_there_counts_as_archived()
    {
        var record = Installed("Kestrel", "Hana");
        Directory.CreateDirectory(Path.Combine(_archive, "Kestrel"));
        File.Copy(record.Path, Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var"));

        var item = Assert.Single(new ArchivePlanner().Plan([record], _archive));

        Assert.Equal(ArchivePlanOutcome.AlreadyArchived, item.Outcome);
    }

    [Fact]
    public void A_different_file_with_the_same_name_is_a_conflict_and_is_not_staged()
    {
        var record = Installed("Kestrel", "Hana");
        var archived = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var");
        File.WriteAllText(archived, "an older upload");
        var queue = Queue();

        var plan = new ArchivePlanner().Plan([record], _archive);
        var staged = ArchivePlanner.Stage(queue, plan);

        Assert.Equal(ArchivePlanOutcome.Conflict, Assert.Single(plan).Outcome);
        Assert.Equal(0, staged);
        Assert.Equal(0, queue.Count);
        Assert.Equal("an older upload", File.ReadAllText(archived));
    }

    [Fact]
    public void Archived_and_unparseable_files_are_skipped()
    {
        var archived = Record(Installed("Kestrel", "Hana").Path, PackageLocation.Archive);
        var odd = Installed("Kestrel", "Hana") with { Creator = null, FullName = null };

        var plan = new ArchivePlanner().Plan([archived, odd], _archive);

        Assert.All(plan, i => Assert.Equal(ArchivePlanOutcome.Skipped, i.Outcome));
    }

    [Fact]
    public void Apply_copies_into_the_archive_and_verifies_the_hash()
    {
        var hana = Installed("Kestrel", "Hana");
        var noor = Installed("Velvet", "Noor", subfolder: "Looks");
        var queue = Queue();

        Assert.Equal(2, ArchivePlanner.Stage(queue, new ArchivePlanner().Plan([hana, noor], _archive)));
        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        var copy = Path.Combine(_archive, "Velvet", "Velvet.Noor.1.var");
        Assert.Equal(FileHash.Sha256(noor.Path), FileHash.Sha256(copy));
        Assert.Equal(FileHash.Sha256(copy), report.Entries[1].Steps[0].Sha256);
        Assert.True(File.Exists(noor.Path));
    }

    [Fact]
    public void A_file_that_appears_in_the_archive_after_staging_is_never_overwritten()
    {
        var hana = Installed("Kestrel", "Hana");
        var queue = Queue();
        ArchivePlanner.Stage(queue, new ArchivePlanner().Plan([hana], _archive));
        var destination = Path.Combine(Directory.CreateDirectory(Path.Combine(_archive, "Kestrel")).FullName, "Kestrel.Hana.1.var");
        File.WriteAllText(destination, "arrived meanwhile");

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Failed, Assert.Single(report.Entries).Status);
        Assert.Equal("arrived meanwhile", File.ReadAllText(destination));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void A_package_already_queued_for_archiving_is_not_staged_twice()
    {
        var hana = Installed("Kestrel", "Hana");
        var queue = Queue();
        var planner = new ArchivePlanner();

        ArchivePlanner.Stage(queue, planner.Plan([hana], _archive));
        var again = ArchivePlanner.Stage(queue, planner.Plan([hana], _archive));

        Assert.Equal(0, again);
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void Two_installed_copies_of_one_package_are_flagged_as_conflicting_in_the_queue()
    {
        var a = Installed("Kestrel", "Hana", subfolder: "A");
        var b = Installed("Kestrel", "Hana", subfolder: "B");
        var queue = Queue();

        ArchivePlanner.Stage(queue, new ArchivePlanner().Plan([a, b], _archive));

        Assert.Equal(2, queue.Count);
        Assert.All(queue.Entries, e => Assert.NotNull(queue.ConflictFor(e.Id)));
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Archiving never deletes.");
    }
}
