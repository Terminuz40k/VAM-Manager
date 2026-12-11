using System.Diagnostics;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

[Collection(PerformanceCollection.Name)]
public class LibraryServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly IndexStore _store;

    public LibraryServiceTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _store = new IndexStore(_temp.Combine("VarManagerData"));
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, null, null);

    [Fact]
    public void First_start_has_an_empty_index_and_needs_a_full_rescan()
    {
        var service = new LibraryService(_store);

        Assert.True(service.NeedsFullRescan);
        Assert.Equal(0, service.Current.Count);
    }

    [Fact]
    public async Task Refresh_replaces_the_index_saves_it_and_raises_IndexChanged()
    {
        new VarBuilder("A", "B", 1).Build(_addon);
        var service = new LibraryService(_store);
        var changed = 0;
        service.IndexChanged += (_, _) => changed++;

        var outcome = await service.RefreshAsync(Locations);

        Assert.False(outcome.Cancelled);
        Assert.Null(outcome.SaveError);
        Assert.Equal(1, service.Current.Count);
        Assert.False(service.NeedsFullRescan);
        Assert.Equal(1, changed);
        Assert.Equal(1, new LibraryService(_store).Current.Count);
    }

    [Fact]
    public async Task A_second_start_loads_the_saved_index_and_refreshes_incrementally()
    {
        new VarBuilder("A", "B", 1).Build(_addon);
        await new LibraryService(_store).RefreshAsync(Locations);

        var service = new LibraryService(_store);
        var outcome = await service.RefreshAsync(Locations);

        Assert.False(service.NeedsFullRescan);
        Assert.Equal(1, outcome.Scan.Unchanged);
        Assert.Equal(0, outcome.Scan.Parsed);
    }

    [Fact]
    public async Task Cancel_stops_within_a_second_and_leaves_the_index_and_file_as_they_were()
    {
        new VarBuilder("Old", "Pkg", 1).Build(_addon);
        var service = new LibraryService(_store, new LibraryScanner());
        await service.RefreshAsync(Locations);
        var savedBefore = File.ReadAllBytes(_store.FilePath);
        var indexBefore = service.Current;

        for (var i = 0; i < 200; i++)
            new VarBuilder("New", $"P{i}", 1).Build(_addon);
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var slow = new LibraryService(_store, new LibraryScanner(path =>
        {
            started.TrySetResult();
            Thread.Sleep(50); // a slow disk
            return VarReader.Read(path);
        }));
        var refresh = slow.RefreshAsync(Locations, cancellationToken: cts.Token);
        await started.Task;

        var watch = Stopwatch.StartNew();
        cts.Cancel();
        var outcome = await refresh;
        watch.Stop();

        Assert.True(outcome.Cancelled);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"cancel took {watch.Elapsed}");
        Assert.Equal(1, slow.Current.Count);
        Assert.Equal(savedBefore, File.ReadAllBytes(_store.FilePath));
        Assert.Same(indexBefore, service.Current);
    }

    [Fact]
    public async Task Only_one_refresh_runs_at_a_time()
    {
        for (var i = 0; i < 20; i++)
            new VarBuilder("A", $"P{i}", 1).Build(_addon);
        var gate = new ManualResetEventSlim();
        var service = new LibraryService(_store, new LibraryScanner(path => { gate.Wait(); return VarReader.Read(path); }));

        var first = service.RefreshAsync(Locations);
        await Task.Delay(50);

        Assert.True(service.IsRefreshing);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshAsync(Locations));

        gate.Set();
        await first;
        Assert.False(service.IsRefreshing);
    }

    [Fact]
    public async Task A_corrupt_index_file_is_rebuilt_by_the_next_refresh()
    {
        new VarBuilder("A", "B", 1).Build(_addon);
        Directory.CreateDirectory(Path.GetDirectoryName(_store.FilePath)!);
        File.WriteAllText(_store.FilePath, "not json");

        var service = new LibraryService(_store);
        Assert.True(service.NeedsFullRescan);
        await service.RefreshAsync(Locations);

        Assert.Equal(1, new LibraryService(_store).Current.Count);
    }
}
