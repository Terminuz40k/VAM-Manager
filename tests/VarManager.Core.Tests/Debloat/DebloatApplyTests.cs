using System.IO.Compression;
using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>D12-4: de-bloat through the pending queue, its dry run, and restoring the original.</summary>
public class DebloatApplyTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly ActionLog _log;

    public DebloatApplyTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoBin()), _log),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null));
        return service.Current;
    }

    private static VarBuilder WithBob(VarBuilder b) => b
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vam", Encoding.UTF8.GetBytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }"))
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vab", Encoding.UTF8.GetBytes(new string('b', 30000)))
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vaj", Encoding.UTF8.GetBytes("{ \"storables\" : [] }"))
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob_D.jpg", Encoding.UTF8.GetBytes(new string('t', 15000)));

    private async Task<(string Look, PendingQueue Queue, DebloatPlan Plan)> Staged()
    {
        WithBob(new VarBuilder("Gale", "Bob", 3)).Build(_addon);
        var look = WithBob(new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana").AddScene("Hana", 1, "SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam")).Build(_addon);
        var index = await Index();
        var plan = new DebloatPlanner(new AssetHashCache(_data)).Plan(index.ByPath(look)!, index, _archive, r => !LookDetection.For(r).IsLook);
        var queue = Queue();
        Assert.Equal(1, DebloatPlanner.Stage(queue, [plan]));
        return (look, queue, plan);
    }

    [Fact]
    public async Task Staging_archives_the_original_first_and_says_what_it_frees()
    {
        var (_, queue, plan) = await Staged();

        var entry = Assert.Single(queue.Entries);
        Assert.Equal(DebloatPlanner.Action, entry.Action);
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Repack], entry.Steps.Select(s => s.Kind));
        Assert.Equal(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var"), entry.Steps[1].ArchiveCopy);
        Assert.Equal("remove 4 files, repoint 4 paths, add dependency Gale.Bob.3", entry.Steps[1].Repack!.Describe());
        Assert.StartsWith("Staged 1 look to de-bloat · frees about ", DebloatPlanner.Notice([plan], 1));
        Assert.True(plan.BytesFreed > 0);
    }

    [Fact]
    public async Task Dry_run_shows_exactly_what_would_change_and_changes_nothing()
    {
        var (look, queue, _) = await Staged();
        var before = File.ReadAllBytes(look);

        var report = queue.DryRun();

        var result = Assert.Single(report.Entries);
        Assert.Equal(EntryRunStatus.WouldRun, result.Status);
        var repack = result.Steps[1].Message!;
        Assert.StartsWith("Would remove 4 files (", repack);
        foreach (var file in new[] { "Bob.vam", "Bob.vab", "Bob.vaj", "Bob_D.jpg" })
            Assert.Contains($"Custom/Hair/Female/Gale/Bob/{file}", repack);
        Assert.Contains("would repoint 2 references in Saves/scene/Hana.json", repack);
        Assert.Contains("would add Gale.Bob.3 to meta.json", repack);
        var details = result.Steps[1].Details!;
        Assert.StartsWith("Would remove 4 files (", details[0]);
        Assert.Equal(
            ["• Custom/Hair/Female/Gale/Bob/Bob.vab", "• Custom/Hair/Female/Gale/Bob/Bob.vaj", "• Custom/Hair/Female/Gale/Bob/Bob.vam", "• Custom/Hair/Female/Gale/Bob/Bob_D.jpg"],
            details.Skip(1).Take(4).Order(StringComparer.Ordinal));
        Assert.Equal(["Would repoint 2 references in:", "• Saves/scene/Hana.json", "Would add to meta.json's dependencies:", "• Gale.Bob.3"], details.Skip(5));
        Assert.Equal(before, File.ReadAllBytes(look));
        Assert.False(File.Exists(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")));
    }

    [Fact]
    public async Task Apply_archives_repacks_logs_and_reports_the_space_freed()
    {
        var (look, queue, _) = await Staged();
        var original = File.ReadAllBytes(look);

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")));
        var read = VarReader.Read(look);
        Assert.Equal(0, read.Content!.Hair);
        Assert.Contains("Gale.Bob.3", read.Meta!.DirectDependencies);
        // The space the package lost on disk, as the Pending summary shows it.
        Assert.Equal(new FileInfo(look).Length - original.Length, report.Space.AddonPackages);
        Assert.True(report.Space.AddonPackages < 0);
        Assert.StartsWith("Removed 4 files", report.Entries[0].Steps[1].Message);
        var logged = _log.ReadAll().Entries.Where(e => !e.DryRun).Select(e => e.Action).ToList();
        Assert.Equal([FileOpKind.Copy, FileOpKind.Replace], logged);
    }

    [Fact]
    public async Task The_staged_de_bloat_survives_a_restart()
    {
        var (look, _, _) = await Staged();

        var reloaded = Queue();
        var report = reloaded.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.Equal(0, VarReader.Read(look).Content!.Hair);
    }

    [Fact]
    public async Task Restore_puts_the_archive_original_back()
    {
        var (look, queue, _) = await Staged();
        var original = File.ReadAllBytes(look);
        queue.Apply(allowWhileVamRunning: false);
        var index = await Index();

        DebloatPlanner.StageRestore(queue, index.ByPath(look)!, Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var"));
        var dry = queue.DryRun();
        Assert.Equal(EntryRunStatus.WouldRun, Assert.Single(dry.Entries).Status);
        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.Equal(original, File.ReadAllBytes(look));
    }

    [Fact]
    public async Task A_look_with_nothing_installed_elsewhere_is_not_staged()
    {
        var look = WithBob(new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana")).Build(_addon);
        var index = await Index();

        var plan = new DebloatPlanner(new AssetHashCache()).Plan(index.ByPath(look)!, index, _archive);

        Assert.False(plan.CanStage);
        Assert.Equal("Nothing it bundles is installed elsewhere as an identical original.", plan.Problem);
        Assert.Equal(0, DebloatPlanner.Stage(Queue(), [plan]));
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
