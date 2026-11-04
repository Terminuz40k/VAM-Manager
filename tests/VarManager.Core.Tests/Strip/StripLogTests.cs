using System.IO.Compression;
using VarManager.Core.Archive;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Strip;

/// <summary>D11-3: the strip log, the Stripped status, restoring the original and redoing a strip on a new version.</summary>
public class StripLogTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly UserStore _user;

    public StripLogTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _user = new UserStore(_data);
        _user.Load();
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

    private string Hana(int version) => new VarBuilder("Kestrel", "Hana", version)
        .DependsOn("Missing.Skin.1", "Missing.Base.1")
        .DependsOn("Plug.In.2")
        .AddScene("Hana")
        .Build(_addon);

    /// <summary>Strips through the queue the way the app does, then writes the log.</summary>
    private async Task<QueueRunReport> Strip(string path, params string[] names)
    {
        var index = await Index();
        var record = index.ByPath(path)!;
        IReadOnlyList<StripCandidate> candidates;
        using (var zip = ZipFile.OpenRead(path))
            candidates = StripAnalyzer.Analyze(zip, _ => true);
        var plan = new StripPlanner().Plan(record, candidates, names, index, _archive, new StripSettings(), _user.ActiveStrip(record.FullName));
        Assert.True(plan.CanStage, plan.Problem);
        var queue = Queue();
        Assert.True(StripPlanner.Stage(queue, plan));
        var report = queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        StripLog.Update(report, _user);
        return report;
    }

    [Fact]
    public async Task A_strip_is_logged_with_the_removed_blocks_and_both_hashes_and_shows_as_Stripped()
    {
        var hana = Hana(1);
        var original = FileHash.Sha256(hana);

        await Strip(hana, "Missing.Skin.1");

        var log = Assert.Single(_user.Strips("Kestrel.Hana"));
        Assert.Equal("Kestrel.Hana.1", log.FullName);
        Assert.True(log.IsActive);
        var removed = Assert.Single(log.Dependencies);
        Assert.Equal("Missing.Skin.1", removed.Name);
        Assert.Contains("Missing.Base.1", removed.Json);
        Assert.Equal(original, log.OriginalSha256);
        Assert.Equal(FileHash.Sha256(hana), log.StrippedSha256);
        Assert.NotEqual(original, log.StrippedSha256);
        Assert.Equal(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var"), log.ArchiveCopy);

        var index = await Index();
        var status = StripLog.Status(index.ByPath(hana)!, index, _user);
        Assert.Equal(ArchiveState.Stripped, status.State);
        Assert.Equal(log.ArchiveCopy, status.MatchedCopy!.Path);
    }

    [Fact]
    public async Task Stripping_again_reuses_the_original_and_adds_to_the_same_record()
    {
        var hana = Hana(1);
        await Strip(hana, "Missing.Skin.1");

        var again = await Strip(hana, "Plug.In.2");

        Assert.Equal([PendingStepKind.Repack], again.Entries.Single().Entry.Steps.Select(s => s.Kind));
        Assert.Single(Directory.GetFiles(_archive, "*.var", SearchOption.AllDirectories));
        var log = Assert.Single(_user.Strips("Kestrel.Hana"));
        Assert.Equal(["Missing.Skin.1", "Plug.In.2"], log.Dependencies.Select(d => d.Name));
        Assert.Contains("licenseType", log.Dependencies[1].Json);
    }

    [Fact]
    public async Task Stripping_again_is_refused_when_the_file_changed_after_the_strip()
    {
        var hana = Hana(1);
        await Strip(hana, "Missing.Skin.1");
        File.Delete(hana);
        new VarBuilder("Kestrel", "Hana", 1).WithDescription("someone else's edit").DependsOn("Plug.In.2").AddScene("Hana").Build(_addon);
        var index = await Index();
        var record = index.ByPath(hana)!;
        IReadOnlyList<StripCandidate> candidates;
        using (var zip = ZipFile.OpenRead(hana))
            candidates = StripAnalyzer.Analyze(zip, _ => true);
        var queue = Queue();
        StripPlanner.Stage(queue, new StripPlanner().Plan(record, candidates, ["Plug.In.2"], index, _archive, new StripSettings(), _user.ActiveStrip("Kestrel.Hana.1")));
        var before = File.ReadAllBytes(hana);

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Blocked, report.Entries.Single().Status);
        Assert.Contains("changed since Var Manager last changed it", report.Entries.Single().Reason);
        Assert.Equal(before, File.ReadAllBytes(hana));
    }

    [Fact]
    public async Task Restore_puts_the_exact_original_back_replacing_the_stripped_file_and_marks_the_log()
    {
        var hana = Hana(1);
        var original = File.ReadAllBytes(hana);
        await Strip(hana, "Missing.Skin.1");
        var log = _user.ActiveStrip("Kestrel.Hana.1")!;

        var queue = Queue();
        DebloatPlanner.StageRestore(queue, (await Index()).ByPath(hana)!, log.ArchiveCopy);
        var report = queue.Apply(allowWhileVamRunning: false);
        StripLog.Update(report, _user);

        Assert.Equal(EntryRunStatus.Done, report.Entries.Single().Status);
        Assert.Equal(original, File.ReadAllBytes(hana));
        Assert.Null(_user.ActiveStrip("Kestrel.Hana.1"));
        Assert.NotNull(Assert.Single(_user.Strips("Kestrel.Hana")).RestoredAt);
        var index = await Index();
        Assert.Equal(ArchiveState.Archived, StripLog.Status(index.ByPath(hana)!, index, _user).State);
    }

    [Fact]
    public async Task A_new_version_is_offered_the_same_strip_and_redo_removes_the_same_dependencies()
    {
        await Strip(Hana(1), "Missing.Skin.1", "Plug.In.2");
        var two = new VarBuilder("Kestrel", "Hana", 2).DependsOn("Missing.Skin.1").DependsOn("Other.Thing.1").AddScene("Hana").Build(_addon);

        var index = await Index();
        var offer = Assert.Single(StripLog.RedoOffers(index, _user));
        Assert.Equal("Kestrel.Hana.2", offer.Package.FullName);
        Assert.Equal(["Missing.Skin.1"], offer.Dependencies);

        await Strip(two, [.. offer.Dependencies]);

        var rescanned = await Index();
        Assert.Equal(["Other.Thing.1"], rescanned.ByPath(two)!.Dependencies);
        Assert.Empty(StripLog.RedoOffers(rescanned, _user));
    }

    [Fact]
    public async Task Disabling_a_stripped_package_deletes_it_against_its_original_without_archiving_it()
    {
        var hana = Hana(1);
        await Strip(hana, "Missing.Skin.1");
        var index = await Index();
        var disabler = new DisablePlanner(stripped: r => _user.ActiveStrip(r.FullName));

        var item = Assert.Single(disabler.Plan([index.ByPath(hana)!], _archive, index));
        var queue = Queue();
        DisablePlanner.Stage(queue, [item]);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal([PendingStepKind.Delete], entry.Steps.Select(s => s.Kind));
        Assert.NotNull(entry.Steps[0].Derived);
        var report = queue.Apply(allowWhileVamRunning: false);
        DisabledRecords.Update(report, _user, _addon);
        StripLog.Update(report, _user);

        Assert.Equal(EntryRunStatus.Done, report.Entries.Single().Status);
        Assert.False(File.Exists(hana));
        Assert.Equal([Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")], Directory.GetFiles(_archive, "*.var", SearchOption.AllDirectories));
        var ended = Assert.Single(_user.Strips("Kestrel.Hana"));
        Assert.True(ended.EndedByDisable);

        // Enable puts the original back; the same strip is offered again.
        index = await Index();
        var queue2 = Queue();
        EnablePlanner.Stage(queue2, EnablePlanner.Plan([index.ByFullName("Kestrel.Hana.1").Single()], _addon, index, _user.Disabled));
        queue2.Apply(allowWhileVamRunning: false);
        index = await Index();
        var offer = StripLog.RedoFor(index.ByPath(hana)!, _user);
        Assert.NotNull(offer);
        Assert.Equal(["Missing.Skin.1"], offer.Dependencies);
    }

    [Fact]
    public async Task Disabling_a_stripped_package_is_refused_when_the_file_changed_after_the_strip()
    {
        var hana = Hana(1);
        await Strip(hana, "Missing.Skin.1");
        File.Delete(hana);
        new VarBuilder("Kestrel", "Hana", 1).WithDescription("someone else's edit").AddScene("Hana").Build(_addon);
        var index = await Index();
        var queue = Queue();
        DisablePlanner.Stage(queue, new DisablePlanner(stripped: r => _user.ActiveStrip(r.FullName)).Plan([index.ByPath(hana)!], _archive, index));

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.NotEqual(EntryRunStatus.Done, report.Entries.Single().Status);
        Assert.Contains("changed since Var Manager changed it", report.Entries.Single().Reason);
        Assert.True(File.Exists(hana));
    }

    [Fact]
    public async Task No_offer_once_the_earlier_strip_was_restored()
    {
        var one = Hana(1);
        await Strip(one, "Missing.Skin.1");
        _user.MarkStripsRestored(["Kestrel.Hana.1"], DateTimeOffset.Now);
        Hana(2);

        Assert.Empty(StripLog.RedoOffers(await Index(), _user));
    }

    [Fact]
    public void The_log_survives_a_reload_of_user_json()
    {
        _user.RecordStrip(new StripRecord
        {
            FullName = "Kestrel.Hana.1",
            StrippedAt = DateTimeOffset.Now,
            Dependencies = [new StrippedDependency { Name = "A.B.1", Json = "{ }" }],
            OriginalSha256 = "aa",
            ArchiveCopy = @"D:\Archive\Kestrel\Kestrel.Hana.1.var",
        });

        var reloaded = new UserStore(_data);
        reloaded.Load();

        var log = reloaded.ActiveStrip("kestrel.hana.1");
        Assert.NotNull(log);
        Assert.Equal("A.B.1", Assert.Single(log.Dependencies).Name);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Nothing should be recycled.");
    }
}
