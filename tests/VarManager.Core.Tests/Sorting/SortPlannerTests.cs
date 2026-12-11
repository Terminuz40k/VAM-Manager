using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Sorting;
using VarManager.Core.User;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.Sorting;

/// <summary>
/// D16-1: Sort into folders. Installed packages go to AddonPackages\Type\Creator, archived ones to
/// Archive\Creator, through Pending; nothing is overwritten.
/// </summary>
public class SortPlannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly string _data;
    private readonly Vam _vam = new();
    private readonly Dictionary<string, string> _chosen = new(StringComparer.OrdinalIgnoreCase);
    private readonly ITestOutputHelper _output;

    public SortPlannerTests(ITestOutputHelper output)
    {
        _output = output;
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), _vam, new Bin()), new ActionLog(_data)),
            _vam,
            () => new QueueLocations(_addon, _archive, _inbox));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, _inbox));
        return service.Current;
    }

    private SortPlanner Planner(Func<string, bool>? pinned = null) =>
        new(r => PackageTypeInfo.Of(r, LookDetection.For(r).IsLook, r.PackageId is { } id ? _chosen.GetValueOrDefault(id) : null), pinned);

    private string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([_addon, .. parts])).FullName;

    private string ArchiveFolder(params string[] parts) => Directory.CreateDirectory(Path.Combine([_archive, .. parts])).FullName;

    [Fact]
    public async Task Installed_packages_go_to_type_and_creator_and_archived_ones_to_creator()
    {
        var hair = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var look = new VarBuilder("Velvet", "Noor", 2).AddAppearancePreset("Noor").Build(Folder("Old stuff", "deep"));
        var archived = new VarBuilder("Moss", "Grove", 3).AddClothing("Grove").Build(ArchiveFolder("misc"));
        var hairBytes = File.ReadAllBytes(hair);
        var archivedBytes = File.ReadAllBytes(archived);
        var index = await Index();
        var queue = Queue();

        var plan = Planner().Plan(index.Records, _addon, _archive);
        var staged = SortPlanner.Stage(queue, plan, "Sort into folders · whole library");

        Assert.Equal(3, staged);
        Assert.All(queue.Entries, e => Assert.Equal(SortPlanner.Action, e.Action));
        Assert.All(queue.Entries, e => Assert.Equal("Sort into folders · whole library", e.Group));
        Assert.All(queue.Entries, e => Assert.Equal(PendingStepKind.Move, Assert.Single(e.Steps).Kind));
        Assert.Contains(queue.Entries, e => e.Title == @"Sort Kestrel.Bob.1 into AddonPackages\Hair\Kestrel");
        Assert.Contains(queue.Entries, e => e.Title == @"Sort Moss.Grove.3 into Archive\Moss");

        // The dry run lists every move as from -> to and touches nothing.
        var dry = queue.DryRun();
        var moves = dry.Entries.SelectMany(e => e.Steps).ToList();
        Assert.Equal(3, moves.Count);
        Assert.All(moves, m => Assert.Equal(FileOpOutcome.WouldRun, m.Outcome));
        Assert.Contains(moves, m => m.Source == hair && m.Destination == Path.Combine(_addon, "Hair", "Kestrel", "Kestrel.Bob.1.var"));
        Assert.Contains(moves, m => m.Source == look && m.Destination == Path.Combine(_addon, "Looks", "Velvet", "Velvet.Noor.2.var"));
        Assert.Contains(moves, m => m.Source == archived && m.Destination == Path.Combine(_archive, "Moss", "Moss.Grove.3.var"));
        Assert.True(File.Exists(hair));

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        Assert.False(File.Exists(hair));
        Assert.Equal(hairBytes, File.ReadAllBytes(Path.Combine(_addon, "Hair", "Kestrel", "Kestrel.Bob.1.var")));
        Assert.True(File.Exists(Path.Combine(_addon, "Looks", "Velvet", "Velvet.Noor.2.var")));
        Assert.False(File.Exists(archived));
        Assert.Equal(archivedBytes, File.ReadAllBytes(Path.Combine(_archive, "Moss", "Moss.Grove.3.var")));
        // Every applied move is in the action log, with its hash.
        var log = new ActionLog(_data).ReadAll().Entries.Where(e => !e.DryRun).ToList();
        Assert.Equal(3, log.Count(e => e.Action == FileOpKind.Move && e.Result == FileOpOutcome.Done && e.Sha256 is not null));

        // Sorting again finds everything in place.
        var again = Planner().Plan((await Index()).Records, _addon, _archive);
        Assert.All(again, i => Assert.Equal(SortOutcome.InPlace, i.Outcome));
        Assert.Equal("Nothing to sort · 3 already sorted", SortPlanner.Notice(again, 0));
    }

    [Fact]
    public async Task Existing_type_and_creator_folders_are_matched_case_insensitively()
    {
        var existing = Folder("hair", "KESTREL");
        var archiveCreator = ArchiveFolder("kestrel");
        var hair = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var archived = new VarBuilder("Kestrel", "Bun", 1).AddHair("Bun").Build(_archive);
        var index = await Index();

        var plan = Planner().Plan(index.Records, _addon, _archive);

        Assert.Equal(Path.Combine(existing, "Kestrel.Bob.1.var"), plan.Single(i => i.Record.Path == hair).Destination);
        Assert.Equal(Path.Combine(archiveCreator, "Kestrel.Bun.1.var"), plan.Single(i => i.Record.Path == archived).Destination);
    }

    [Fact]
    public async Task A_same_named_file_at_the_destination_is_a_conflict_and_never_overwritten()
    {
        var hair = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var other = Path.Combine(Folder("Hair", "Kestrel"), "Kestrel.Bob.1.var");
        File.WriteAllText(other, "not a package, but in the way");
        var twinA = new VarBuilder("Velvet", "Twin", 1).AddHair("Twin").Build(Folder("A"));
        var twinB = new VarBuilder("Velvet", "Twin", 1).AddHair("Twin").Build(Folder("B"));
        var index = await Index();
        var queue = Queue();

        var plan = Planner().Plan(index.Records.Where(r => r.Path != other), _addon, _archive);
        var staged = SortPlanner.Stage(queue, plan, "g");

        var conflict = plan.Single(i => i.Record.Path == hair);
        Assert.Equal(SortOutcome.Conflict, conflict.Outcome);
        Assert.Contains("never overwritten", conflict.Reason);
        // Two copies going to the same name: one moves, the other is a conflict.
        var twins = plan.Where(i => i.Record.Path == twinA || i.Record.Path == twinB).ToList();
        Assert.Equal([SortOutcome.Move, SortOutcome.Conflict], twins.Select(i => i.Outcome).Order());
        var movedTwin = twins.Single(i => i.Outcome == SortOutcome.Move).Record.Path;
        Assert.Equal(1, staged);
        Assert.Contains("2 conflicts", SortPlanner.Notice(plan, staged));

        // A file that appears at the destination after staging isn't overwritten at Apply either.
        File.WriteAllText(Path.Combine(Folder("Hair", "Velvet"), "Velvet.Twin.1.var"), "arrived later");
        var report = queue.Apply(allowWhileVamRunning: false);
        Assert.NotEqual(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.True(File.Exists(movedTwin));
        Assert.Equal("arrived later", File.ReadAllText(Path.Combine(_addon, "Hair", "Velvet", "Velvet.Twin.1.var")));
        Assert.Equal("not a package, but in the way", File.ReadAllText(other));
    }

    [Fact]
    public async Task Re_uploads_pinned_copies_and_other_locations_stay_where_they_are()
    {
        var reupload = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").WithDescription("v2").Build(ArchiveFolder("Kestrel", "_reuploads", "2026-01-02"));
        var pinned = new VarBuilder("Kestrel", "Old", 1).AddHair("Old").Build(_archive);
        var inbox = new VarBuilder("Moss", "New", 1).AddHair("New").Build(_inbox);
        var index = await Index();

        var plan = Planner(p => string.Equals(p, pinned, StringComparison.OrdinalIgnoreCase)).Plan(index.Records, _addon, _archive);

        Assert.All(plan, i => Assert.Equal(SortOutcome.Skipped, i.Outcome));
        Assert.Contains("_reuploads", plan.Single(i => i.Record.Path == reupload).Reason);
        Assert.Contains("strip log", plan.Single(i => i.Record.Path == pinned).Reason);
        Assert.Contains("only installed and archived", plan.Single(i => i.Record.Path == inbox).Reason);
    }

    [Fact]
    public async Task An_archive_copy_a_real_strip_log_points_at_stays_where_it_is()
    {
        var original = new VarBuilder("Kestrel", "Old", 1).AddHair("Old").Build(ArchiveFolder("misc"));
        var other = new VarBuilder("Kestrel", "Other", 1).AddHair("Other").Build(ArchiveFolder("misc"));
        var user = new UserStore(_data);
        user.Load();
        user.RecordStrip(new StripRecord
        {
            FullName = "Kestrel.Old.1",
            StrippedAt = DateTimeOffset.Now,
            Dependencies = [new StrippedDependency { Name = "A.B.1", Json = "{ }" }],
            OriginalSha256 = FileHash.Sha256(original),
            // As the strip wrote it: not necessarily in the case or form the index uses.
            ArchiveCopy = original.ToUpperInvariant(),
        });
        var index = await Index();

        // Wired as in App.xaml.cs: the pinned set comes from the strip log in user.json.
        var pinned = user.StripArchiveCopies();
        var plan = new SortPlanner(r => PackageTypeInfo.Of(r, false, null), pinned.Contains).Plan(index.Records, _addon, _archive);

        var kept = plan.Single(i => i.Record.Path == original);
        Assert.Equal(SortOutcome.Skipped, kept.Outcome);
        Assert.Contains("strip log", kept.Reason);
        Assert.Equal(SortOutcome.Move, plan.Single(i => i.Record.Path == other).Outcome);
    }

    [Fact]
    public void Staging_a_whole_library_sort_of_5000_moves_is_fast()
    {
        var records = Enumerable.Range(0, 5000).Select(i => new IndexRecord
        {
            Path = Path.Combine(_archive, "misc", $"Creator{i % 100}.Package{i}.1.var"),
            Location = PackageLocation.Archive,
            FullName = $"Creator{i % 100}.Package{i}.1",
            Creator = $"Creator{i % 100}",
            Package = $"Package{i}",
            Version = 1,
        }).ToList();
        var queue = Queue();
        // Something already queued that one of the sort moves conflicts with.
        queue.Stage("Archive", "Package7", [PendingStep.Recycle(records[7].Path)]);
        var plan = Planner().Plan(records, _addon, _archive);
        var changed = 0;
        queue.Changed += (_, _) => changed++;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var staged = SortPlanner.Stage(queue, plan, "Sort into folders · whole library");
        watch.Stop();
        _output.WriteLine($"Staged {staged} sort moves in {watch.ElapsedMilliseconds} ms");

        Assert.Equal(5000, staged);
        Assert.Equal(5001, queue.Count);
        Assert.Equal(1, changed); // one save and one notification for the whole sort
        Assert.Equal(5001, new PendingQueue(_data, new FileOps(() => new FileOpsLocations(_addon, _archive), _vam, new Bin()), _vam, () => new QueueLocations(_addon, _archive, _inbox)).Count);
        Assert.NotNull(queue.ConflictFor(queue.Entries[0].Id));
        Assert.Equal(2, queue.Entries.Count(e => queue.ConflictFor(e.Id) is not null));
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Staging took {watch.Elapsed}.");
    }

    [Fact]
    public async Task A_file_name_that_does_not_parse_is_skipped()
    {
        File.Copy(new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_temp.Path), Path.Combine(_addon, "no version.var"));
        var index = await Index();

        var item = Assert.Single(Planner().Plan(index.Records, _addon, _archive));

        Assert.Equal(SortOutcome.Skipped, item.Outcome);
        Assert.Contains("Creator.Package.Version", item.Reason);
    }

    [Fact]
    public async Task Apply_is_blocked_while_VaM_runs()
    {
        new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var index = await Index();
        var queue = Queue();
        SortPlanner.Stage(queue, Planner().Plan(index.Records, _addon, _archive), "g");
        _vam.Running = true;

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.True(report.BlockedByVam);
        Assert.True(File.Exists(Path.Combine(_addon, "Kestrel.Bob.1.var")));
        Assert.Single(queue.Entries);
    }

    [Fact]
    public async Task Reclassify_changes_the_destination_and_moves_nothing_by_itself()
    {
        var hair = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var index = await Index();
        var record = index.ByPath(hair)!;
        Assert.Equal(@"AddonPackages\Hair\Kestrel", Planner().Preview(record, _addon, _archive).Folder);

        _chosen["Kestrel.Bob"] = "Clothing";

        var preview = Planner().Preview(record, _addon, _archive);
        Assert.Equal(@"AddonPackages\Clothing\Kestrel", preview.Folder);
        Assert.False(preview.InPlace);
        Assert.True(File.Exists(hair));
        Assert.Equal(Path.Combine(_addon, "Clothing", "Kestrel", "Kestrel.Bob.1.var"), Assert.Single(Planner().Plan([record], _addon, _archive)).Destination);
    }

    [Fact]
    public async Task Preview_says_when_it_is_sorted_already_or_in_the_way()
    {
        var sorted = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(Folder("Hair", "Kestrel"));
        var blocked = new VarBuilder("Velvet", "Bun", 1).AddHair("Bun").Build(_addon);
        File.WriteAllText(Path.Combine(Folder("Hair", "Velvet"), "Velvet.Bun.1.var"), "in the way");
        var archived = new VarBuilder("Moss", "Grove", 1).AddClothing("Grove").Build(_archive);
        var index = await Index();

        var inPlace = Planner().Preview(index.ByPath(sorted)!, _addon, _archive);
        var conflict = Planner().Preview(index.ByPath(blocked)!, _addon, _archive);
        var archive = Planner().Preview(index.ByPath(archived)!, _addon, _archive);
        var noArchive = Planner().Preview(index.ByPath(archived)!, _addon, null);

        Assert.True(inPlace.InPlace);
        Assert.Equal(@"AddonPackages\Hair\Kestrel", inPlace.Folder);
        Assert.Contains("never overwritten", conflict.Reason);
        Assert.Equal(@"Archive\Moss", archive.Folder);
        Assert.Null(noArchive.Folder);
        Assert.Contains("archive folder", noArchive.Reason);
    }

    [Fact]
    public async Task A_package_already_queued_to_be_sorted_is_not_staged_twice()
    {
        new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var index = await Index();
        var queue = Queue();
        var plan = Planner().Plan(index.Records, _addon, _archive);

        Assert.Equal(1, SortPlanner.Stage(queue, plan, "g"));
        Assert.Equal(0, SortPlanner.Stage(queue, plan, "g"));
        Assert.Equal("Nothing new to sort · 1 already in the queue", SortPlanner.Notice(plan, 0));
        Assert.Single(queue.Entries);
    }

    [Fact]
    public async Task Tags_favorites_ratings_notes_and_the_type_choice_stay_attached_after_the_move()
    {
        var hair = new VarBuilder("Kestrel", "Bob", 1).AddHair("Bob").Build(_addon);
        var user = new UserStore(_data);
        user.Load();
        user.AddTag(["Kestrel.Bob"], "short");
        user.SetFavorite(["Kestrel.Bob"], true);
        user.SetRating(["Kestrel.Bob"], 4);
        user.SetNote([("Kestrel.Bob", (int?)1)], "fine");
        user.SetSortType(["Kestrel.Bob"], "Clothing");
        _chosen["Kestrel.Bob"] = user.SortType("Kestrel.Bob")!;
        var queue = Queue();
        SortPlanner.Stage(queue, Planner().Plan((await Index()).Records, _addon, _archive), "g");
        queue.Apply(allowWhileVamRunning: false);

        var moved = Assert.Single((await Index()).Records);
        var reloaded = new UserStore(_data);
        reloaded.Load();

        Assert.Equal(Path.Combine(_addon, "Clothing", "Kestrel", "Kestrel.Bob.1.var"), moved.Path);
        Assert.Equal(["short"], reloaded.Tags(moved.PackageId));
        Assert.True(reloaded.IsFavorite(moved.PackageId));
        Assert.Equal(4, reloaded.Rating(moved.PackageId));
        Assert.Equal("fine", reloaded.Note(moved.PackageId, moved.Version));
        Assert.Equal("Clothing", reloaded.SortType(moved.PackageId));
        Assert.False(File.Exists(hair));
    }

    private sealed class Vam : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }

    private sealed class Bin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Sort never recycles");
    }
}
