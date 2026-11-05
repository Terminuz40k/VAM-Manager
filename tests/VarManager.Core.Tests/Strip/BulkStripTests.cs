using System.IO.Compression;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Strip;

/// <summary>D11-4: one dependency stripped from every package that lists it, as one Pending group.</summary>
public class BulkStripTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;

    public BulkStripTests()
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

    private IReadOnlyList<BulkStripItem> Plan(PackageIndex index, StripSettings settings)
    {
        var graph = new DependencyGraph(index);
        var missing = graph.MissingReport().Single(m => m.Reference == "Gone.Skin.1");
        return BulkStrip.Plan(missing.Reference, missing.NeededBy, (record, name) =>
        {
            using var zip = ZipFile.OpenRead(record.Path);
            var candidates = StripAnalyzer.Analyze(zip, r => graph.Resolve(r) is null);
            return new StripPlanner().Plan(record, candidates, [name], index, _archive, settings);
        });
    }

    /// <summary>Two looks list the missing skin, one only through an installed hair, one uses it on the character.</summary>
    private void Library()
    {
        new VarBuilder("Gale", "Hair", 1).DependsOn("Gone.Skin.1").AddHair("Hair").Build(_addon);
        new VarBuilder("Kestrel", "Ana", 1).DependsOn("Gone.Skin.1").DependsOn("Other.Thing.2").AddScene("Ana").Build(_addon);
        new VarBuilder("Kestrel", "Bea", 1).DependsOn("gone.skin.1").AddScene("Bea").Build(_addon);
        new VarBuilder("Kestrel", "Cid", 1).DependsOn("Gale.Hair.1", "Gone.Skin.1").AddScene("Cid").Build(_addon);
        new VarBuilder("Kestrel", "Dee", 1).DependsOn("Gone.Skin.1").AddScene("Dee", 1, "Gone.Skin.1:/Custom/Atom/Person/Textures/skin_D.jpg").Build(_addon);
    }

    [Fact]
    public async Task Every_package_that_lists_it_is_staged_in_one_group_and_nested_ones_are_skipped()
    {
        Library();
        var index = await Index();

        var items = Plan(index, new StripSettings());
        var queue = Queue();
        var staged = BulkStrip.Stage(queue, "Gone.Skin.1", items);

        Assert.Equal(4, staged);
        Assert.All(queue.Entries, e => Assert.Equal("Strip · Gone.Skin.1", e.Group));
        Assert.Equal(["Gale.Hair.1", "Kestrel.Ana.1", "Kestrel.Bea.1", "Kestrel.Dee.1"], queue.Entries.Select(e => e.Title.Split(" from ")[1]).Order());
        Assert.Equal("gone.skin.1", items.Single(i => i.Package.FullName == "Kestrel.Bea.1").Name);
        Assert.Contains(queue.Entries.Single(e => e.Title.EndsWith("Kestrel.Dee.1")).Warnings, w => w.StartsWith("Gone.Skin.1 is used by the character"));
        Assert.Equal(
            "Staged 4 strips of Gone.Skin.1 · 1 skipped (Kestrel.Cid.1): it only has it nested under another dependency",
            BulkStrip.Notice("Gone.Skin.1", items, staged));
        Assert.Equal(0, BulkStrip.Stage(queue, "Gone.Skin.1", items));
        Assert.StartsWith("Nothing new to strip of Gone.Skin.1 · 4 already in the queue", BulkStrip.Notice("Gone.Skin.1", items, 0));

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        var after = new DependencyGraph(await Index()).MissingReport().Single(m => m.Reference == "Gone.Skin.1");
        Assert.Equal(["Kestrel.Cid.1"], after.NeededBy.Select(r => r.FullName));
    }

    [Fact]
    public async Task Block_skips_the_packages_that_use_it_and_stages_the_rest()
    {
        Library();
        var index = await Index();

        var items = Plan(index, new StripSettings { WhenUsed = StripUsePolicy.Block });
        var staged = BulkStrip.Stage(Queue(), "Gone.Skin.1", items);

        Assert.Equal(3, staged);
        var notice = BulkStrip.Notice("Gone.Skin.1", items, staged);
        Assert.Contains("1 skipped (Kestrel.Dee.1): The package uses what you ticked", notice);
        Assert.Contains("1 skipped (Kestrel.Cid.1): it only has it nested", notice);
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
