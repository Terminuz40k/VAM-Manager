using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>
/// D12-4 / D18-2: two de-bloats never undo each other. A package a queued de-bloat points at is held
/// back, and a package a queued de-bloat changes, or one sent at the same time, is never pointed at.
/// </summary>
public class DebloatHoldTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;

    public DebloatHoldTests()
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

    private static VarBuilder WithBob(VarBuilder b) => b
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vam", Encoding.UTF8.GetBytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }"))
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vab", Encoding.UTF8.GetBytes(new string('b', 30000)))
        .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vaj", Encoding.UTF8.GetBytes("{ \"storables\" : [] }"));

    private static VarBuilder WithCap(VarBuilder b) => b
        .AddFile("Custom/Clothing/Female/Moss/Cap/Cap.vam", Encoding.UTF8.GetBytes("{ \"itemType\" : \"ClothingFemale\", \"uid\" : \"Moss:Cap\" }"))
        .AddFile("Custom/Clothing/Female/Moss/Cap/Cap.vab", Encoding.UTF8.GetBytes(new string('c', 30000)))
        .AddFile("Custom/Clothing/Female/Moss/Cap/Cap.vaj", Encoding.UTF8.GetBytes("{ \"storables\" : [] }"));

    private static bool NotALook(IndexRecord r) => !LookDetection.For(r).IsLook;

    /// <summary>
    /// Gale.Bob.3 is the original of Bob. Moss.Bundle.1 (not a look) bundles a copy of Bob and the only
    /// Cap; its de-bloat (pointing at Gale.Bob.3) is queued. Kestrel.Hana.1 is a look bundling a Cap copy.
    /// </summary>
    private async Task<(PackageIndex Index, PendingQueue Queue, DebloatPlanner Planner)> QueuedBundle()
    {
        WithBob(new VarBuilder("Gale", "Bob", 3)).Build(_addon);
        WithCap(WithBob(new VarBuilder("Moss", "Bundle", 1))).Build(_addon);
        WithCap(new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana").AddScene("Hana", 1, "SELF:/Custom/Clothing/Female/Moss/Cap/Cap.vam")).Build(_addon);
        new VarBuilder("Ann", "Other", 1).AddScene("Other").Build(_addon);
        var index = await Index();
        var planner = new DebloatPlanner(new AssetHashCache(_data));
        var queue = Queue();
        var bundle = index.ByFullName("Moss.Bundle.1")[0];
        var plan = planner.Plan(bundle, index, _archive, r => NotALook(r) && r != bundle);
        Assert.Equal("add dependency Gale.Bob.3", plan.Spec!.Describe().Split(", ").Last());
        Assert.Equal(1, DebloatPlanner.Stage(queue, [plan]));
        return (index, queue, planner);
    }

    [Fact]
    public async Task A_package_a_queued_de_bloat_points_at_is_held_back()
    {
        var (index, queue, _) = await QueuedBundle();
        var bob = index.ByFullName("Gale.Bob.3")[0];
        var other = index.ByFullName("Ann.Other.1")[0];

        var hold = DebloatHold.For([bob, other], queue.Entries, NotALook);

        Assert.Equal([bob], hold.Held);
        Assert.Equal([other], hold.Send);
        Assert.Contains("Gale.Bob.3 held back", hold.Notice());
    }

    [Fact]
    public async Task A_queued_de_bloat_source_is_never_pointed_at()
    {
        var (index, queue, planner) = await QueuedBundle();
        var look = index.ByFullName("Kestrel.Hana.1")[0];
        var bundle = index.ByFullName("Moss.Bundle.1")[0];

        // Without the hold, the look's Cap would point at Moss.Bundle.1, which the queued de-bloat changes.
        var unguarded = planner.Plan(look, index, _archive, NotALook);
        Assert.True(unguarded.CanStage);
        Assert.Contains(unguarded.Spec!.AddDependencies, d => d.FullName == "Moss.Bundle.1");

        var hold = DebloatHold.For([look], queue.Entries, NotALook);
        var guarded = planner.Plan(look, index, _archive, hold.CanBeTarget);

        Assert.Equal([look], hold.Send);
        Assert.Empty(hold.Held);
        Assert.False(hold.CanBeTarget(bundle));
        Assert.True(hold.CanBeTarget(index.ByFullName("Gale.Bob.3")[0]));
        Assert.False(guarded.CanStage);
        Assert.Equal("", hold.Notice());
    }

    [Fact]
    public async Task Packages_sent_together_are_never_pointed_at_each_other()
    {
        WithCap(new VarBuilder("Moss", "Bundle", 1)).Build(_addon);
        WithCap(new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana")).Build(_addon);
        var index = await Index();
        var bundle = index.ByFullName("Moss.Bundle.1")[0];
        var look = index.ByFullName("Kestrel.Hana.1")[0];

        var hold = DebloatHold.For([bundle, look], Queue().Entries, NotALook);

        Assert.False(hold.CanBeTarget(bundle));
        Assert.False(new DebloatPlanner(new AssetHashCache(_data)).Plan(look, index, _archive, hold.CanBeTarget).CanStage);
        Assert.True(new DebloatPlanner(new AssetHashCache(_data)).Plan(look, index, _archive, NotALook).CanStage);
    }

    [Fact]
    public async Task Other_queued_actions_and_latest_references_are_handled()
    {
        WithBob(new VarBuilder("Gale", "Bob", 3)).Build(_addon);
        var index = await Index();
        var bob = index.ByFullName("Gale.Bob.3")[0];
        // A queued de-bloat pointing at "Gale.Bob.latest" holds every version back.
        var debloat = new PendingEntry
        {
            Action = DebloatPlanner.Action,
            Title = "De-bloat X",
            Steps = [PendingStep.RepackWith(_temp.Combine("X.var"), _temp.Combine("A", "X.var"),
                new RepackSpec { References = { ["Custom/x.json"] = "Gale.Bob.latest:/Custom/Hair/Female/Gale/Bob/Bob.vam" } })],
        };
        Assert.Equal([bob], DebloatHold.For([bob], [debloat], NotALook).Held);

        // Other actions don't hold anything back.
        var archive = new PendingEntry { Action = "Archive", Title = "Archive Gale.Bob.3", Steps = [PendingStep.Copy(bob.Path, _temp.Combine("A", "Gale.Bob.3.var"))] };
        var hold = DebloatHold.For([bob], [archive], NotALook);
        Assert.Equal([bob], hold.Send);
        Assert.False(hold.CanBeTarget(bob)); // sent now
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
