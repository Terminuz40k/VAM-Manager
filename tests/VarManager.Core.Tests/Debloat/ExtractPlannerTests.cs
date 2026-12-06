using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>R1-6: a bundled morph or texture is copied out of a package to the same path in the VaM folder.</summary>
public sealed class ExtractPlannerTests : IDisposable
{
    private const string Vmi = "Custom/Atom/Person/Morphs/female_genitalia/Kestrel/Labia.vmi";
    private const string Vmb = "Custom/Atom/Person/Morphs/female_genitalia/Kestrel/Labia.vmb";
    private const string Face = "Custom/Atom/Person/Textures/Kestrel/faceD.jpg";

    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly string _package;
    private readonly AssetItem _morph;
    private readonly AssetItem _texture;

    public ExtractPlannerTests()
    {
        _vam = Directory.CreateDirectory(_temp.Combine("VaM")).FullName;
        _addon = Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
        _package = new VarBuilder("Kestrel", "Hana", 1)
            .AddFile(Vmi, [1, 2, 3])
            .AddFile(Vmb, [4, 5, 6, 7])
            .AddFile(Face, [8, 9])
            .Build(_addon);
        var items = AssetGrouper.Group([Vmi, Vmb, Face]);
        _morph = items.Single(i => i.Kind == AssetKind.Morph);
        _texture = items.Single(i => i.Kind == AssetKind.Texture);
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new Bin()), _log),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private string OnDisk(string entry) => Path.Combine(_vam, entry.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public void A_morph_goes_with_both_its_files_to_the_same_path_in_the_VaM_folder_on_Apply()
    {
        var before = File.ReadAllBytes(_package);
        var queue = Queue();

        Assert.Null(ExtractPlanner.Stage(queue, _package, "Kestrel.Hana.1", _morph, _vam));

        var entry = Assert.Single(queue.Entries);
        Assert.Equal("Extract morph Labia from Kestrel.Hana.1", entry.Title);
        Assert.Equal(2, entry.Steps.Count);
        Assert.False(File.Exists(OnDisk(Vmi)));

        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(allowWhileVamRunning: false).Entries).Status);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(OnDisk(Vmi)));
        Assert.Equal([4, 5, 6, 7], File.ReadAllBytes(OnDisk(Vmb)));
        Assert.Equal(before, File.ReadAllBytes(_package)); // the package is only read
        Assert.Empty(Directory.GetFiles(_vam, "*" + FileOps.PartialSuffix, SearchOption.AllDirectories));
        var logged = _log.ReadAll().Entries.Where(e => e.Action == FileOpKind.Extract).ToList();
        Assert.Equal(2, logged.Count);
        Assert.All(logged, e => Assert.NotNull(e.Sha256));
        Assert.Contains(logged, e => e.Destination == OnDisk(Vmb));
    }

    [Fact]
    public void A_texture_goes_alone_and_dry_run_writes_nothing()
    {
        var queue = Queue();

        Assert.Null(ExtractPlanner.Stage(queue, _package, "Kestrel.Hana.1", _texture, _vam));
        Assert.Equal("Extract texture faceD.jpg from Kestrel.Hana.1", Assert.Single(queue.Entries).Title);

        var dry = Assert.Single(queue.DryRun().Entries);
        Assert.Equal(FileOpOutcome.WouldRun, Assert.Single(dry.Steps).Outcome);
        Assert.False(File.Exists(OnDisk(Face)));

        queue.Apply(allowWhileVamRunning: false);
        Assert.Equal([8, 9], File.ReadAllBytes(OnDisk(Face)));
    }

    [Fact]
    public void A_file_already_in_the_VaM_folder_is_never_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OnDisk(Vmb))!);
        File.WriteAllBytes(OnDisk(Vmb), [42]);
        var queue = Queue();

        var problem = ExtractPlanner.Stage(queue, _package, "Kestrel.Hana.1", _morph, _vam);

        Assert.Equal("Labia.vmb is already in your VaM folder; it's never overwritten.", problem);
        Assert.Empty(queue.Entries);

        // Appearing between staging and Apply: the step fails, the file stays.
        File.Delete(OnDisk(Vmb));
        Assert.Null(ExtractPlanner.Stage(queue, _package, "Kestrel.Hana.1", _morph, _vam));
        Assert.Equal("It's already in the queue.", ExtractPlanner.Stage(queue, _package, "Kestrel.Hana.1", _morph, _vam));
        File.WriteAllBytes(OnDisk(Vmb), [42]);
        Assert.NotEqual(EntryRunStatus.Done, Assert.Single(queue.Apply(allowWhileVamRunning: false).Entries).Status);
        Assert.Equal([42], File.ReadAllBytes(OnDisk(Vmb)));
    }

    [Fact]
    public void Nothing_is_written_into_the_archive_or_outside_the_VaM_folder()
    {
        var ops = new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new Bin());
        var into = ops.Extract(_package, Face, Path.Combine(_archive, "faceD.jpg"), new FileOpOptions());
        Assert.Equal(FileOpOutcome.Blocked, into.Outcome);
        Assert.False(File.Exists(Path.Combine(_archive, "faceD.jpg")));

        var escaping = new AssetItem(AssetKind.Texture, "../escape.jpg", ["../escape.jpg"]);
        Assert.Equal("../escape.jpg would land outside the VaM folder.", ExtractPlanner.Stage(Queue(), _package, "Kestrel.Hana.1", escaping, _vam));
    }

    [Fact]
    public void A_whole_folder_is_staged_at_once_grouped_and_what_is_there_is_skipped()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OnDisk(Face))!);
        File.WriteAllBytes(OnDisk(Face), [42]);
        var hair = new AssetItem(AssetKind.Hair, "Custom/Hair/Female/K/Bob/Bob.vam", ["Custom/Hair/Female/K/Bob/Bob.vam"]);
        var queue = Queue();

        var batch = ExtractPlanner.StageAll(queue, _package, "Kestrel.Hana.1", [_morph, _texture, hair], _vam, "Skin");

        Assert.Equal(new ExtractBatch(1, 1, 0, 0), batch);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal("Extract Skin from Kestrel.Hana.1", entry.GroupName);
        Assert.Equal("Staged 1 to extract: on Apply it goes to the same paths in your VaM folder · 1 already in your VaM folder, never overwritten",
            ExtractPlanner.Notice(batch));

        var again = ExtractPlanner.StageAll(queue, _package, "Kestrel.Hana.1", [_morph, _texture], _vam, "Skin");
        Assert.Equal(new ExtractBatch(0, 1, 1, 0), again);
        Assert.StartsWith("Nothing new to extract · 1 already in your VaM folder", ExtractPlanner.Notice(again));

        Assert.Equal(EntryRunStatus.Done, Assert.Single(queue.Apply(allowWhileVamRunning: false).Entries).Status);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(OnDisk(Vmi)));
        Assert.Equal([42], File.ReadAllBytes(OnDisk(Face)));
    }

    [Fact]
    public void Hair_and_clothing_are_not_offered()
    {
        var hair = new AssetItem(AssetKind.Hair, "Custom/Hair/Female/K/Bob/Bob.vam", ["Custom/Hair/Female/K/Bob/Bob.vam"]);

        Assert.False(ExtractPlanner.CanExtract(hair));
        Assert.True(ExtractPlanner.CanExtract(_morph));
        Assert.NotNull(ExtractPlanner.Stage(Queue(), _package, "Kestrel.Hana.1", hair, _vam));
    }

    [Fact]
    public void The_notice_says_where_the_files_go()
    {
        var folder = Path.Combine("Custom", "Atom", "Person", "Morphs", "female_genitalia", "Kestrel");
        Assert.Equal($"Staged extracting Labia: on Apply its 2 files go to {folder} in your VaM folder", ExtractPlanner.Notice(_morph));
    }

    [Fact]
    public void An_extract_step_survives_a_restart()
    {
        Assert.Null(ExtractPlanner.Stage(Queue(), _package, "Kestrel.Hana.1", _texture, _vam));

        var reloaded = Queue(); // pending.json is read on construction

        var step = Assert.Single(Assert.Single(reloaded.Entries).Steps);
        Assert.Equal(PendingStepKind.Extract, step.Kind);
        Assert.Equal(Face, step.Entry);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class Bin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Extract never recycles.");
    }
}
